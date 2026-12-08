using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

namespace Coop
{
    internal static class AssemblyHellscape
    {
        private const string ImmutableAssemblyName = "System.Collections.Immutable";

        private static readonly string[] RedirectedAssemblies = new string[]
        {
            ImmutableAssemblyName,
            "System.Runtime.CompilerServices.Unsafe",
            "Microsoft.Bcl.AsyncInterfaces",
            "System.Threading.Tasks.Extensions",
            "System.Text.Json",
            "System.Text.Encodings.Web",
            "Serilog",
            "System.Diagnostics.DiagnosticSource",
            "System.Memory",
            "System.Buffers",
            "System.Numerics.Vectors",
            "System.Threading.Channels",
            "Autofac",
        };

        /// <summary>
        /// Creates runtime binding redirects for any assembly listed in <see cref="RedirectedAssemblies"/>.
        /// </summary>
        public static void CreateAssemblyBindingRedirects()
        {
            var coopDirectory = Path.GetDirectoryName(typeof(AssemblyHellscape).Assembly.Location);
            var immutablePath = Path.Combine(coopDirectory, ImmutableAssemblyName + ".dll");

            // BLSE can resolve Roslyn's request before Coop's handler runs, so load Coop's copy during startup.
            var immutableAssembly = File.Exists(immutablePath) ? Assembly.LoadFrom(immutablePath) : null;
            var loadedRedirects = new Lazy<Dictionary<string, Assembly>>(() => RedirectedAssemblies
                .ToDictionary(name => name, name => name == ImmutableAssemblyName && immutableAssembly != null
                    ? immutableAssembly
                    : AppDomain.CurrentDomain.Load(name)));

            AppDomain.CurrentDomain.AssemblyResolve += (sender, args) => {
                var requestedAssembly = new AssemblyName(args.Name);
                if (loadedRedirects.Value.TryGetValue(requestedAssembly.Name, out Assembly assembly))
                {
                    return assembly;
                }

                return null;
            };
        }
    }
}
