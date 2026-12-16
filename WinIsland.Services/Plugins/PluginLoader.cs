using System.Reflection;
using System.Runtime.Loader;
using Microsoft.Extensions.Logging;
using WinIsland.Core.Interfaces;

namespace WinIsland.Services.Plugins;

/// <summary>
/// Loads modules from %APPDATA%\WinIsland\plugins\&lt;Name&gt;\&lt;Name&gt;.dll. Every plugin gets its own load
/// context, so its private dependencies cannot clash with the host's or with other plugins'. The contract
/// assembly (WinIsland.Core) always comes from the host so that the interface types are the same type.
/// Plugins run in-process with the host's full trust: only install plugins you trust.
/// </summary>
public sealed class PluginLoader : IPluginLoader
{
    private static readonly string ContractAssembly = typeof(IIslandModule).Assembly.GetName().Name!;

    private readonly ILogger<PluginLoader> _log;

    public PluginLoader(ILogger<PluginLoader> log) => _log = log;

    public static string DefaultDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WinIsland", "plugins");

    public IReadOnlyList<IIslandModule> LoadAll(string? directory = null)
    {
        directory ??= DefaultDirectory;
        var modules = new List<IIslandModule>();
        if (!Directory.Exists(directory)) return modules;

        foreach (var folder in Directory.EnumerateDirectories(directory))
        {
            string name = Path.GetFileName(folder);
            string main = Path.Combine(folder, name + ".dll");
            if (!File.Exists(main))
            {
                _log.LogWarning("Plugin folder '{Folder}' has no {Name}.dll; skipped", name, name);
                continue;
            }

            try
            {
                var found = LoadOne(main);
                modules.AddRange(found);
                _log.LogInformation("Plugin '{Plugin}' loaded {Count} module(s)", name, found.Count);
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "Plugin '{Plugin}' failed to load and was skipped", name);
            }
        }
        return modules;
    }

    private List<IIslandModule> LoadOne(string path)
    {
        var context = new PluginLoadContext(path);
        var assembly = context.LoadFromAssemblyPath(path);
        var result = new List<IIslandModule>();

        foreach (var type in assembly.GetExportedTypes())
        {
            if (type.IsAbstract || type.IsInterface || !typeof(IIslandModule).IsAssignableFrom(type)) continue;
            if (type.GetConstructor(Type.EmptyTypes) is null)
            {
                _log.LogWarning("Plugin type {Type} needs a public parameterless constructor; skipped", type.FullName);
                continue;
            }

            if (Activator.CreateInstance(type) is IIslandModule module) result.Add(module);
        }
        return result;
    }

    private sealed class PluginLoadContext : AssemblyLoadContext
    {
        private readonly AssemblyDependencyResolver _resolver;
        private readonly string _folder;

        public PluginLoadContext(string mainAssemblyPath)
            : base(Path.GetFileNameWithoutExtension(mainAssemblyPath), isCollectible: false)
        {
            _resolver = new AssemblyDependencyResolver(mainAssemblyPath);
            _folder = Path.GetDirectoryName(mainAssemblyPath)!;
        }

        protected override Assembly? Load(AssemblyName name)
        {
            // Null means "ask the default context", which is where the host's own assemblies live.
            if (string.Equals(name.Name, ContractAssembly, StringComparison.OrdinalIgnoreCase)) return null;

            string? path = _resolver.ResolveAssemblyToPath(name);
            if (path is null && name.Name is not null)
            {
                string sibling = Path.Combine(_folder, name.Name + ".dll");
                if (File.Exists(sibling)) path = sibling;   // plugins shipped without a .deps.json
            }
            return path is null ? null : LoadFromAssemblyPath(path);
        }

        protected override IntPtr LoadUnmanagedDll(string unmanagedDllName)
        {
            string? path = _resolver.ResolveUnmanagedDllToPath(unmanagedDllName);
            return path is null ? IntPtr.Zero : LoadUnmanagedDllFromPath(path);
        }
    }
}
