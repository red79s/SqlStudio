using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Resources;
using System.Runtime.CompilerServices;
using System.Xml.Linq;

namespace SqlStudio.EnumImporter
{
    /// <summary>
    /// Reads the EF6 model that code-first migrations embed in the assembly (the "Target"
    /// resource of each migration is a gzipped EDMX). The EDMX of the latest migration holds the
    /// exact entity/property to table/column mapping, including pluralized table names, fluent
    /// ToTable/HasColumnName configuration and inheritance.
    /// </summary>
    internal class Ef6ModelReader
    {
        private const string MigrationIdGetterName = "System.Data.Entity.Migrations.Infrastructure.IMigrationMetadata.get_Id";

        // CLR type full name -> conceptual entity type name
        private readonly Dictionary<string, string> _entityByClrType = new Dictionary<string, string>();
        // conceptual entity type name -> base entity type name
        private readonly Dictionary<string, string> _baseTypeByEntity = new Dictionary<string, string>();
        // (entity type name, property name) -> (table, column)
        private readonly Dictionary<(string Entity, string Property), (string Table, string Column)> _columns =
            new Dictionary<(string, string), (string, string)>();

        public static Ef6ModelReader TryRead(Assembly ass, IEnumerable<Type> types)
        {
            var reader = new Ef6ModelReader();
            foreach (var edmx in GetLatestModels(ass, types))
            {
                reader.AddModel(edmx);
            }
            return reader._entityByClrType.Count > 0 ? reader : null;
        }

        public bool IsEntity(Type type) => _entityByClrType.ContainsKey(type.FullName ?? "");

        public bool TryGetColumn(Type type, string propertyName, out string table, out string column)
        {
            table = column = null;
            if (!_entityByClrType.TryGetValue(type.FullName ?? "", out var entity))
                return false;

            // Look at the type itself first, then its base types (TPH/TPT inheritance).
            var visited = new HashSet<string>();
            while (entity != null && visited.Add(entity))
            {
                if (_columns.TryGetValue((entity, propertyName), out var mapping))
                {
                    table = mapping.Table;
                    column = mapping.Column;
                    return true;
                }
                _baseTypeByEntity.TryGetValue(entity, out entity);
            }
            return false;
        }

        /// <summary>
        /// Finds the latest migration per migrations namespace (one per DbContext) and returns its model.
        /// </summary>
        private static IEnumerable<XDocument> GetLatestModels(Assembly ass, IEnumerable<Type> types)
        {
            var resourceNames = new HashSet<string>(ass.GetManifestResourceNames());
            var migrations = new List<(string Namespace, string Id, string ResourceName)>();

            foreach (var type in types)
            {
                var resourceName = type.FullName + ".resources";
                if (!resourceNames.Contains(resourceName))
                    continue;

                var id = TryGetMigrationId(type);
                if (id != null)
                    migrations.Add((type.Namespace ?? "", id, resourceName));
            }

            foreach (var group in migrations.GroupBy(m => m.Namespace))
            {
                // Migration ids start with a timestamp (yyyyMMddHHmmssf), so they sort chronologically.
                var latest = group.OrderByDescending(m => m.Id, StringComparer.Ordinal).First();
                var edmx = TryReadTarget(ass, latest.ResourceName);
                if (edmx != null)
                    yield return edmx;
            }
        }

        private static string TryGetMigrationId(Type type)
        {
            try
            {
                var getter = type.GetMethod(MigrationIdGetterName, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                if (getter == null || getter.ReturnType != typeof(string))
                    return null;

                // The getter only returns a constant, so no constructor needs to run.
                var instance = RuntimeHelpers.GetUninitializedObject(type);
                return getter.Invoke(instance, null) as string;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static XDocument TryReadTarget(Assembly ass, string resourceName)
        {
            try
            {
                using var stream = ass.GetManifestResourceStream(resourceName);
                if (stream == null)
                    return null;

                using var reader = new ResourceReader(stream);
                var target = reader.Cast<System.Collections.DictionaryEntry>()
                    .FirstOrDefault(e => (string)e.Key == "Target").Value as string;
                if (string.IsNullOrEmpty(target))
                    return null;

                using var compressed = new MemoryStream(Convert.FromBase64String(target));
                using var gzip = new GZipStream(compressed, CompressionMode.Decompress);
                return XDocument.Load(gzip);
            }
            catch (Exception)
            {
                return null;
            }
        }

        private void AddModel(XDocument edmx)
        {
            var conceptual = edmx.Descendants().FirstOrDefault(e => e.Name.LocalName == "ConceptualModels");
            var storage = edmx.Descendants().FirstOrDefault(e => e.Name.LocalName == "StorageModels");
            var mappings = edmx.Descendants().FirstOrDefault(e => e.Name.LocalName == "Mappings");
            if (conceptual == null || storage == null || mappings == null)
                return;

            // Conceptual model: entity type names, their CLR types and base types.
            foreach (var schema in conceptual.Elements().Where(e => e.Name.LocalName == "Schema"))
            {
                var ns = (string)schema.Attribute("Namespace");
                foreach (var entityType in schema.Elements().Where(e => e.Name.LocalName == "EntityType"))
                {
                    var name = (string)entityType.Attribute("Name");
                    var clrType = entityType.Attributes().FirstOrDefault(a => a.Name.LocalName == "ClrType")?.Value;
                    if (name == null)
                        continue;

                    var fullName = ns + "." + name;
                    if (clrType != null)
                        _entityByClrType[clrType.Split(',')[0].Trim()] = fullName;

                    var baseType = (string)entityType.Attribute("BaseType");
                    if (baseType != null)
                        _baseTypeByEntity[fullName] = ResolveAlias(schema, baseType);
                }
            }

            // Storage model: entity set name -> table name.
            var tableByStoreSet = new Dictionary<string, string>();
            foreach (var entitySet in storage.Descendants().Where(e => e.Name.LocalName == "EntitySet"))
            {
                var name = (string)entitySet.Attribute("Name");
                if (name != null)
                    tableByStoreSet[name] = (string)entitySet.Attribute("Table") ?? name;
            }

            // Mapping: entity type -> fragments (table) -> property/column.
            foreach (var typeMapping in mappings.Descendants().Where(e => e.Name.LocalName == "EntityTypeMapping"))
            {
                var entityNames = ParseTypeNames((string)typeMapping.Attribute("TypeName"));
                foreach (var fragment in typeMapping.Elements().Where(e => e.Name.LocalName == "MappingFragment"))
                {
                    var storeSet = (string)fragment.Attribute("StoreEntitySet");
                    if (storeSet == null || !tableByStoreSet.TryGetValue(storeSet, out var table))
                        continue;

                    foreach (var scalar in fragment.Elements().Where(e => e.Name.LocalName == "ScalarProperty"))
                    {
                        var property = (string)scalar.Attribute("Name");
                        var column = (string)scalar.Attribute("ColumnName");
                        if (property == null || column == null)
                            continue;

                        foreach (var entityName in entityNames)
                            _columns[(entityName, property)] = (table, column);
                    }
                }
            }
        }

        private static string ResolveAlias(XElement schema, string typeName)
        {
            var alias = (string)schema.Attribute("Alias");
            if (alias != null && typeName.StartsWith(alias + "."))
                return (string)schema.Attribute("Namespace") + typeName.Substring(alias.Length);
            return typeName;
        }

        /// <summary>
        /// TypeName can be "Ns.Type", "IsTypeOf(Ns.Type)" or several separated by ';'.
        /// </summary>
        private static List<string> ParseTypeNames(string typeName)
        {
            var res = new List<string>();
            if (string.IsNullOrEmpty(typeName))
                return res;

            foreach (var part in typeName.Split(';'))
            {
                var name = part.Trim();
                if (name.StartsWith("IsTypeOf(", StringComparison.Ordinal) && name.EndsWith(")"))
                    name = name.Substring("IsTypeOf(".Length, name.Length - "IsTypeOf(".Length - 1).Trim();
                if (name.Length > 0)
                    res.Add(name);
            }
            return res;
        }
    }
}
