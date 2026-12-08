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

        private static readonly Dictionary<string, Assembly> LoadedRedirects = RedirectedAssemblies
            .ToDictionary(name => name, LoadRedirectAssembly);

        private static Assembly LoadRedirectAssembly(string name)
        {
            var assembly = AppDomain.CurrentDomain.Load(name);
            if (name != ImmutableAssemblyName)
            {
                return assembly;
            }

            var coopDirectory = Path.GetDirectoryName(typeof(AssemblyHellscape).Assembly.Location);
            var coopPath = Path.Combine(coopDirectory, name + ".dll");

            // A simple-name bind can pick up another module's older copy (ButterLib ships 1.2.5.0), which Roslyn can't load from.
            if (File.Exists(coopPath) && AssemblyName.GetAssemblyName(coopPath).Version > assembly.GetName().Version)
            {
                return Assembly.LoadFrom(coopPath);
            }

            return assembly;
        }

        /// <summary>
        /// Creates runtime binding redirects for any assembly listed in <see cref="RedirectedAssemblies"/>.
        /// </summary>
        public static void CreateAssemblyBindingRedirects()
        {
            AppDomain.CurrentDomain.AssemblyResolve += (sender, args) => {
                var requestedAssembly = new AssemblyName(args.Name);
                if (LoadedRedirects.TryGetValue(requestedAssembly.Name, out Assembly assembly))
                {
                    return assembly;
                }

                return null;
            };
        }
    }
}
