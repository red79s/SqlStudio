using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace SqlStudio.EnumImporter
{
    /// <summary>
    /// Approximates EF6 code-first table naming when no migration model is embedded in the assembly:
    /// entities are the DbSet&lt;T&gt; types of a DbContext (and classes deriving from them), the table is
    /// the [Table] name or the pluralized class name, and derived types without [Table] share the base
    /// table (TPH). Fluent API configuration in OnModelCreating cannot be seen this way.
    /// </summary>
    internal class Ef6ConventionNaming
    {
        private const string DbContextTypeName = "System.Data.Entity.DbContext";
        private const string PluralizationServiceTypeName = "System.Data.Entity.Infrastructure.Pluralization.EnglishPluralizationService";

        private readonly HashSet<Type> _entities;
        private readonly Func<string, string> _pluralize;

        private Ef6ConventionNaming(HashSet<Type> entities, Func<string, string> pluralize)
        {
            _entities = entities;
            _pluralize = pluralize;
        }

        public static Ef6ConventionNaming TryCreate(IEnumerable<Type> types)
        {
            var allTypes = types.ToList();
            var contexts = allTypes.Where(t => t.IsClass && !t.IsAbstract && DerivesFrom(t, DbContextTypeName)).ToList();
            if (contexts.Count == 0)
                return null;

            var entities = new HashSet<Type>();
            foreach (var context in contexts)
            {
                foreach (var property in SafeGetProperties(context))
                {
                    var propertyType = property.PropertyType;
                    if (propertyType.IsGenericType &&
                        (propertyType.GetGenericTypeDefinition().FullName == "System.Data.Entity.DbSet`1" ||
                         propertyType.GetGenericTypeDefinition().FullName == "System.Data.Entity.IDbSet`1"))
                    {
                        entities.Add(propertyType.GetGenericArguments()[0]);
                    }
                }
            }

            // Classes deriving from an entity are entities too (inheritance mapping).
            foreach (var type in allTypes.Where(t => t.IsClass))
            {
                if (SafeBaseTypes(type).Any(entities.Contains))
                    entities.Add(type);
            }

            if (entities.Count == 0)
                return null;

            return new Ef6ConventionNaming(entities, CreatePluralizer(contexts[0]));
        }

        public bool IsEntity(Type type) => _entities.Contains(type);

        /// <summary>
        /// Table of the property: inherited properties live in the table of the type that declares them.
        /// </summary>
        public string GetTableName(Type type, PropertyInfo property)
        {
            var declaringType = property.DeclaringType;
            return GetTableName(declaringType != null && IsEntity(declaringType) ? declaringType : type);
        }

        public string GetTableName(Type type)
        {
            var tableName = EfEnumImporter.GetTableAttributeName(type);
            if (tableName != null)
                return tableName;

            // No [Table] on a derived entity: table-per-hierarchy, stored in the base entity's table.
            if (type.BaseType != null && IsEntity(type.BaseType))
                return GetTableName(type.BaseType);

            return _pluralize(type.Name);
        }

        private static Func<string, string> CreatePluralizer(Type dbContextType)
        {
            // Use EF6's own pluralizer so names match what EF generated.
            try
            {
                var efAssembly = SafeBaseTypes(dbContextType).First(t => t.FullName == DbContextTypeName).Assembly;
                var serviceType = efAssembly.GetType(PluralizationServiceTypeName);
                var pluralizeMethod = serviceType?.GetMethod("Pluralize", new[] { typeof(string) });
                if (pluralizeMethod != null)
                {
                    var service = Activator.CreateInstance(serviceType);
                    return name =>
                    {
                        try { return (string)pluralizeMethod.Invoke(service, new object[] { name }) ?? SimplePluralize(name); }
                        catch (Exception) { return SimplePluralize(name); }
                    };
                }
            }
            catch (Exception)
            {
                // Fall back to the simple rules below.
            }
            return SimplePluralize;
        }

        private static string SimplePluralize(string name)
        {
            if (string.IsNullOrEmpty(name))
                return name;

            var lower = name.ToLowerInvariant();
            if (lower.EndsWith("s") || lower.EndsWith("x") || lower.EndsWith("z") || lower.EndsWith("ch") || lower.EndsWith("sh"))
                return name + "es";
            if (lower.EndsWith("y") && name.Length > 1 && "aeiou".IndexOf(lower[lower.Length - 2]) < 0)
                return name.Substring(0, name.Length - 1) + "ies";
            return name + "s";
        }

        private static bool DerivesFrom(Type type, string baseTypeFullName)
        {
            return SafeBaseTypes(type).Any(t => t.FullName == baseTypeFullName);
        }

        private static IEnumerable<Type> SafeBaseTypes(Type type)
        {
            var result = new List<Type>();
            try
            {
                for (var t = type.BaseType; t != null; t = t.BaseType)
                    result.Add(t);
            }
            catch (Exception)
            {
                // Base type in an assembly that could not be loaded.
            }
            return result;
        }

        private static PropertyInfo[] SafeGetProperties(Type type)
        {
            try
            {
                return type.GetProperties(BindingFlags.Instance | BindingFlags.Public);
            }
            catch (Exception)
            {
                return Array.Empty<PropertyInfo>();
            }
        }
    }
}
