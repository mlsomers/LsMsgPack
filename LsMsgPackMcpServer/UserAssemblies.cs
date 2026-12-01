using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json.Nodes;

namespace LsMsgPack.Tools
{
  /// <summary>
  /// Loads the user's compiled assemblies into the default context of a tool, with their dependencies (deps.json of the build output) and the shared frameworks they name
  /// (runtimeconfig.json, e.g. ASP.NET Core).
  /// <para>Shared by lsmsgpack-mcp (<c>ClassReader</c>, the read-as worker) and lsmsgpack-ts (<c>ModelAssemblies</c>): the file is linked into both projects. Which assemblies are the tool's
  /// own (LsMsgPack's, by identity) is for each tool to say.</para>
  /// </summary>
  internal static class UserAssemblies
  {
    /// <summary>
    /// Loads the assembly at <paramref name="assemblyPath"/> (a full path) and resolves the assemblies it needs: its deps.json, then the shared frameworks, then its own folder.
    /// </summary>
    internal static Assembly Load(string assemblyPath)
    {
      AssemblyDependencyResolver resolver = new AssemblyDependencyResolver(assemblyPath);
      List<string> frameworkFolders = FrameworkFolders(assemblyPath);
      string folder = Path.GetDirectoryName(assemblyPath);
      AssemblyLoadContext.Default.Resolving += (context, name) =>
      {
        string path = resolver.ResolveAssemblyToPath(name);
        if (path is null)
        {
          foreach (string candidate in frameworkFolders.Select(f => Path.Combine(f, name.Name + ".dll")).Concat(new[] { Path.Combine(folder, name.Name + ".dll") }))
          {
            if (File.Exists(candidate))
            {
              path = candidate;
              break;
            }
          }
        }
        return path is null ? null : context.LoadFromAssemblyPath(path);
      };
      return AssemblyLoadContext.Default.LoadFromAssemblyPath(assemblyPath);
    }

    /// <summary>
    /// The referenced assembly, null when it is not available here.
    /// </summary>
    internal static Assembly TryLoad(AssemblyName name)
    {
      try
      {
        return AssemblyLoadContext.Default.LoadFromAssemblyName(name);
      }
      catch (Exception) // not available here
      {
        return null;
      }
    }

    /// <summary>
    /// The types of the assembly that load (e.g. not controllers of a framework that is not here: the models still count).
    /// </summary>
    internal static Type[] TypesOf(Assembly assembly)
    {
      try
      {
        return assembly.GetTypes();
      }
      catch (ReflectionTypeLoadException ex)
      {
        return ex.Types.Where(t => t != null).ToArray();
      }
    }

    /// <summary>
    /// An assembly of the framework, by its name (System*, Microsoft*, netstandard, mscorlib).
    /// </summary>
    internal static bool IsFramework(Assembly assembly)
    {
      string name = assembly.GetName().Name ?? string.Empty;
      return name.StartsWith("System", StringComparison.Ordinal) || name.StartsWith("Microsoft", StringComparison.Ordinal) || name == "netstandard" || name == "mscorlib";
    }

    /// <summary>
    /// The folders of the shared frameworks other than Microsoft.NETCore.App that the assembly's runtimeconfig.json names, of the version this runtime has (or the newest).
    /// </summary>
    private static List<string> FrameworkFolders(string assemblyPath)
    {
      List<string> folders = new List<string>();
      string config = Path.ChangeExtension(assemblyPath, ".runtimeconfig.json");
      if (!File.Exists(config))
        return folders;
      try
      {
        JsonNode root = JsonNode.Parse(File.ReadAllText(config));
        JsonNode options = root?["runtimeOptions"];
        List<string> names = new List<string>();
        if (options?["framework"]?["name"] != null)
          names.Add((string)options["framework"]["name"]);
        if (options?["frameworks"] is JsonArray frameworks)
          names.AddRange(frameworks.Select(f => (string)f?["name"]).Where(n => n != null));

        string runtime = Path.GetDirectoryName(typeof(object).Assembly.Location); // .../shared/Microsoft.NETCore.App/<version>
        string shared = Path.GetDirectoryName(Path.GetDirectoryName(runtime));
        string version = Path.GetFileName(runtime);
        foreach (string name in names.Where(n => !string.Equals(n, "Microsoft.NETCore.App", StringComparison.OrdinalIgnoreCase)))
        {
          string framework = Path.Combine(shared, name);
          if (!Directory.Exists(framework))
            continue;
          string same = Path.Combine(framework, version);
          folders.Add(Directory.Exists(same) ? same : Directory.GetDirectories(framework).OrderBy(d => Version.TryParse(Path.GetFileName(d).Split('-')[0], out Version v) ? v : new Version()).Last());
        }
      }
      catch (Exception) // without the shared frameworks: their types fail when they are used
      {
      }
      return folders;
    }
  }
}
