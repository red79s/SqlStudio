using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations.Schema;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace SqlStudio.EnumImporter
{
    public class EfEnumImporter
    {
        public List<ColumnDescription> Import(string fileName)
        {
            // The assembly is read into memory and loaded into a collectible load context,
            // so the file is not locked and is unloaded again once the import is done.
            var loadContext = new InMemoryAssemblyLoadContext(Path.GetDirectoryName(Path.GetFullPath(fileName)));
            try
            {
                var ass = loadContext.LoadFromBytes(fileName);
                return ImportFromAssembly(ass);
            }
            finally
            {
                loadContext.Unload();
            }
        }

        // Kept in a separate method so no references to loaded types outlive the load context.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private List<ColumnDescription> ImportFromAssembly(Assembly ass)
        {
            Type[] types;
            try
            {
                types = ass.GetTypes();
            }
            catch (ReflectionTypeLoadException ex)
            {
                // Some types could not be loaded (missing dependencies), use the ones that could.
                types = ex.Types.Where(t => t != null).ToArray();
            }

            // Best source: the EF6 model embedded by code-first migrations (exact table/column names).
            // Otherwise: EF6 naming conventions for the entities exposed as DbSet<T> on a DbContext.
            // Otherwise: every class, named from [Table]/[Column] attributes or the class/property name.
            var model = Ef6ModelReader.TryRead(ass, types);
            var conventions = model == null ? Ef6ConventionNaming.TryCreate(types) : null;

            var res = new List<ColumnDescription>();
            foreach (var type in types)
            {
                if (!type.IsClass || type.IsEnum)
                    continue;

                try
                {
                    if (model != null)
                    {
                        if (model.IsEntity(type))
                            res.AddRange(GetEnumColumns(type, prop => model.TryGetColumn(type, prop.Name, out var table, out var column) ? (table, column) : default));
                    }
                    else if (conventions != null)
                    {
                        if (conventions.IsEntity(type))
                            res.AddRange(GetEnumColumns(type, prop => IsNotMapped(prop) ? default : (conventions.GetTableName(type, prop), GetColumnName(prop))));
                    }
                    else
                    {
                        res.AddRange(GetEnumColumns(type, prop => IsNotMapped(prop) ? default : (GetTableAttributeName(type) ?? type.Name, GetColumnName(prop))));
                    }
                }
                catch (Exception ex) when (ex is FileNotFoundException || ex is FileLoadException || ex is TypeLoadException)
                {
                    // A property type depends on an assembly that could not be resolved, skip this class.
                }
            }

            // Derived entities in TPH inheritance share the base table, so the same column can show up more than once.
            return res
                .GroupBy(c => (c.TableName.ToLowerInvariant(), c.ColumnName.ToLowerInvariant()))
                .Select(g => g.First())
                .ToList();
        }

        /// <summary>
        /// Returns enum columns of the type. The mapper returns (table, column) for a property, or default to skip it.
        /// </summary>
        private List<ColumnDescription> GetEnumColumns(Type type, Func<PropertyInfo, (string Table, string Column)> mapper)
        {
            var enumColumns = new List<ColumnDescription>();

            foreach (var property in type.GetProperties(BindingFlags.Instance | BindingFlags.Public))
            {
                var enumType = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
                if (!enumType.IsEnum)
                    continue;

                var (table, column) = mapper(property);
                if (table == null || column == null)
                    continue;

                var colDesc = new ColumnDescription
                {
                    AssemblyName = type.Assembly.GetName().Name,
                    TableName = table,
                    ColumnName = column,
                    EnumValues = GetEnumValues(enumType)
                };

                if (colDesc.EnumValues.Count > 0)
                {
                    enumColumns.Add(colDesc);
                }
            }

            return enumColumns;
        }

        private static bool IsNotMapped(PropertyInfo property)
        {
            return property.CustomAttributes.Any(x => x.AttributeType.Name == "NotMappedAttribute");
        }

        internal static string GetTableAttributeName(Type type)
        {
            var tableAttribute = type.CustomAttributes.FirstOrDefault(x => x.AttributeType.Name == "TableAttribute");
            if (tableAttribute != null && tableAttribute.ConstructorArguments.Count > 0)
            {
                return tableAttribute.ConstructorArguments[0].Value as string;
            }
            return null;
        }

        private string GetColumnName(PropertyInfo propType)
        {
            var columnAttribute = propType.CustomAttributes.FirstOrDefault(x => x.AttributeType.Name == "ColumnAttribute");
            if (columnAttribute != null)
            {
                if (columnAttribute.ConstructorArguments.Count == 1 && columnAttribute.ConstructorArguments[0].Value is string columnName)
                    return columnName;
            }
            return propType.Name;
        }

        private List<EnumValue> GetEnumValues(Type type)
        {
            var enumValues = new List<EnumValue>();
            foreach (var value in Enum.GetValues(type))
            {
                long numericValue;
                try
                {
                    // Works for all underlying types (byte, short, int, long, uint, ...).
                    // Only ulong values above long.MaxValue cannot be represented and are skipped.
                    numericValue = Convert.ToInt64(value);
                }
                catch (OverflowException)
                {
                    continue;
                }

                enumValues.Add(new EnumValue { Name = value.ToString(), Value = numericValue });
            }

            return enumValues;
        }
    }
}
