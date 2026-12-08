using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

namespace Coop
{
    internal static class AssemblyHellscape
    {
        private static readonly string[] RedirectedAssemblies = new string[]
        {
            "System.Collections.Immutable",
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
            var coopDirectory = Path.GetDirectoryName(typeof(AssemblyHellscape).Assembly.Location);
            var coopPath = Path.Combine(coopDirectory, name + ".dll");

            // A simple-name bind can pick up an older copy from another module.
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
