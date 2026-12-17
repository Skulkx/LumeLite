using System.IO;
using System.Reflection;
using System.Runtime.Loader;

namespace LumeLite.Core.Plugins;

/// <summary>
/// Discovers plugins under <c>plugins/&lt;Name&gt;/&lt;Name&gt;.dll</c> and loads each into its
/// own collectible <see cref="AssemblyLoadContext"/>. A broken plugin never prevents the
/// application from starting: the failure is reported through the host's status bar and the
/// remaining plugins still load.
/// </summary>
public static class PluginLoader
{
    public static IReadOnlyList<LoadedPlugin> LoadAll(string pluginsDirectory, IPluginHost host)
    {
        var loaded = new List<LoadedPlugin>();

        if (!Directory.Exists(pluginsDirectory)) return loaded;

        foreach (string directory in Directory.EnumerateDirectories(pluginsDirectory)
                                                   .OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
        {
            string name = Path.GetFileName(directory);
            string path = Path.Combine(directory, name + ".dll");
            if (!File.Exists(path)) continue;

            PluginLoadContext? context = null;
            try
            {
                context = new PluginLoadContext(path, directory, typeof(ILogViewerPlugin).Assembly);
                Assembly assembly = context.LoadFromAssemblyPath(Path.GetFullPath(path));

                Type? pluginType = GetLoadableTypes(assembly)
                    .Where(t => typeof(ILogViewerPlugin).IsAssignableFrom(t)
                                && t is { IsAbstract: false, IsInterface: false }
                                && t.GetConstructor(Type.EmptyTypes) is not null)
                    .OrderBy(t => t.FullName, StringComparer.Ordinal)
                    .FirstOrDefault();

                if (pluginType is null)
                {
                    context.Unload();
                    continue;
                }

                var plugin = (ILogViewerPlugin)Activator.CreateInstance(pluginType)!;
                plugin.Initialize(host);
                loaded.Add(new LoadedPlugin(plugin, context));
                context = null;   // ownership passed to LoadedPlugin
            }
            catch (Exception)
            {
                context?.Unload();
                host.SetStatus($"Plugin {name} could not be loaded.");
            }
        }

        return loaded;
    }

    /// <summary>
    /// A plugin whose assembly references a missing dependency throws from GetTypes; keep the
    /// types that did load so a single bad type does not hide the plugin's real entry point.
    /// </summary>
    private static IEnumerable<Type> GetLoadableTypes(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            return ex.Types.Where(t => t is not null)!;
        }
    }

    private sealed class PluginLoadContext : AssemblyLoadContext
    {
        private readonly AssemblyDependencyResolver _resolver;
        private readonly string _pluginDirectory;
        private readonly string _sharedCoreName;

        public PluginLoadContext(string pluginPath, string pluginDirectory, Assembly coreAssembly)
            : base(Path.GetFileNameWithoutExtension(pluginPath), isCollectible: true)
        {
            _resolver        = new AssemblyDependencyResolver(pluginPath);
            _pluginDirectory = pluginDirectory;
            _sharedCoreName  = coreAssembly.GetName().Name ?? "LumeLite.Core";
        }

        protected override Assembly? Load(AssemblyName assemblyName)
        {
            string? name = assemblyName.Name;
            if (name is null) return null;

            // Core (which carries the plugin contract) and any host assembly must come from the
            // default context, otherwise the plugin's ILogViewerPlugin is a different type than
            // the host's and the plugin would be silently ignored.
            if (string.Equals(name, _sharedCoreName, StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("LumeLite.", StringComparison.OrdinalIgnoreCase))
                return null;

            string? path = _resolver.ResolveAssemblyToPath(assemblyName);
            if (path is not null) return LoadFromAssemblyPath(path);

            string candidate = Path.Combine(_pluginDirectory, name + ".dll");
            return File.Exists(candidate) ? LoadFromAssemblyPath(candidate) : null;
        }

        protected override IntPtr LoadUnmanagedDll(string unmanagedDllName)
        {
            string? path = _resolver.ResolveUnmanagedDllToPath(unmanagedDllName);
            return path is not null ? LoadUnmanagedDllFromPath(path) : IntPtr.Zero;
        }
    }
}

/// <summary>One running plugin plus the load context it must be unloaded with.</summary>
public sealed class LoadedPlugin : IDisposable
{
    private readonly ILogViewerPlugin _plugin;
    private readonly AssemblyLoadContext _context;

    internal LoadedPlugin(ILogViewerPlugin plugin, AssemblyLoadContext context)
    {
        _plugin  = plugin;
        _context = context;
    }

    public ILogViewerPlugin Plugin => _plugin;

    public void Dispose()
    {
        try { _plugin.Shutdown(); }
        catch (Exception) { /* shutting down - a failing plugin must not block exit */ }
        _context.Unload();
    }
}
