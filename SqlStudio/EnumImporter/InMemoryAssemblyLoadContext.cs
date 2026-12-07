using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;

namespace SqlStudio.EnumImporter
{
    /// <summary>
    /// Collectible load context that loads assemblies from in-memory copies of the files,
    /// so no file handles are kept open. Dependencies are resolved from the given directory,
    /// unless they are already loaded by the application (e.g. framework assemblies).
    /// </summary>
    internal class InMemoryAssemblyLoadContext : AssemblyLoadContext
    {
        private readonly string _probeDirectory;

        public InMemoryAssemblyLoadContext(string probeDirectory)
            : base(name: "EnumImport", isCollectible: true)
        {
            _probeDirectory = probeDirectory;
        }

        public Assembly LoadFromBytes(string fileName)
        {
            using var stream = new MemoryStream(File.ReadAllBytes(fileName));
            return LoadFromStream(stream);
        }

        protected override Assembly Load(AssemblyName assemblyName)
        {
            // Share assemblies the application already has, so types like attributes match.
            if (Default.Assemblies.Any(a => AssemblyName.ReferenceMatchesDefinition(assemblyName, a.GetName())))
                return null;

            var candidate = Path.Combine(_probeDirectory, assemblyName.Name + ".dll");
            if (File.Exists(candidate))
                return LoadFromBytes(candidate);

            // Fall back to the default context (shared framework etc.).
            return null;
        }
    }
}
