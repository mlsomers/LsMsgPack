package lsmsgpack.explorer

import com.intellij.ide.plugins.cl.PluginAwareClassLoader
import com.intellij.openapi.Disposable
import com.intellij.openapi.application.PathManager
import com.intellij.openapi.components.Service
import com.intellij.openapi.components.service
import com.intellij.openapi.extensions.PluginDescriptor
import com.intellij.openapi.util.SystemInfo
import java.io.IOException
import java.nio.file.Files
import java.nio.file.Path

/**
 * The inspector process of the IDE, shared by the open explorers (each has its own document in it). Started with the first request, stopped with the IDE.
 */
@Service(Service.Level.APP)
class InspectorService : Disposable {
  private var client: InspectorClient? = null
  private var clientDotnet: String? = null

  /** The client for the runtime of the settings (a new one when it was changed: the explorers load their data in it again). */
  @Synchronized
  fun client(): InspectorClient {
    val dotnet = findDotnet(ExplorerSettings.getInstance().state.dotnetPath ?: "")
    val current = client
    if (current != null && clientDotnet == dotnet)
      return current
    current?.close()
    val created = InspectorClient(dotnet, inspectorAssembly().toString())
    client = created
    clientDotnet = dotnet
    return created
  }

  @Synchronized
  override fun dispose() {
    client?.close()
    client = null
  }

  companion object {
    /**
     * This plugin, from the class loader the IDE loads its classes with (PluginManagerCore.getPlugin is internal API); null when they are not
     * loaded as a plugin.
     */
    val pluginDescriptor: PluginDescriptor? get() = (InspectorService::class.java.classLoader as? PluginAwareClassLoader)?.pluginDescriptor

    fun getInstance(): InspectorService = service()

    /** LsMsgPackInspector.dll in the plugin's folder (-Dlsmsgpack.inspector=... for another build). */
    fun inspectorAssembly(): Path = bundledAssembly("lsmsgpack.inspector", "inspector", "LsMsgPackInspector.dll", "The MsgPack inspector")

    /** LsMsgPackMcp.dll, the MCP server (lsmsgpack-mcp) in the plugin's folder (-Dlsmsgpack.mcp=... for another build). */
    fun mcpAssembly(): Path = bundledAssembly("lsmsgpack.mcp", "mcp", "LsMsgPackMcp.dll", "The MCP server")

    private fun bundledAssembly(property: String, folder: String, file: String, what: String): Path {
      System.getProperty(property)?.let { return Path.of(it) }
      val plugin = pluginDescriptor ?: throw IOException("The MsgPack Explorer plugin is not loaded.")
      val assembly = plugin.pluginPath.resolve(folder).resolve(file)
      if (!Files.isRegularFile(assembly))
        throw IOException("$what is missing from the plugin: $assembly")
      return assembly
    }

    /**
     * The dotnet that runs the inspector: the one of the settings, the .NET runtime Rider brings for its backend (lib/ReSharperHost/<platform>/dotnet),
     * dotnet on the PATH, in DOTNET_ROOT, or else "dotnet" (starting it fails with a message about the runtime).
     */
    fun findDotnet(configured: String): String {
      if (configured.isNotBlank())
        return configured.trim()
      bundledDotnet()?.let { return it.toString() }
      dotnetOnPath()?.let { return it.toString() }
      val name = if (SystemInfo.isWindows) "dotnet.exe" else "dotnet"
      System.getenv("DOTNET_ROOT")?.let { root ->
        val inRoot = Path.of(root, name)
        if (Files.isRegularFile(inRoot))
          return inRoot.toString()
      }
      return name
    }

    /** The dotnet on the PATH of the IDE, null when there is none. */
    fun dotnetOnPath(): Path? {
      val name = if (SystemInfo.isWindows) "dotnet.exe" else "dotnet"
      for (folder in (System.getenv("PATH") ?: "").split(java.io.File.pathSeparatorChar)) {
        if (folder.isBlank())
          continue
        val onPath = try {
          Path.of(folder, name)
        } catch (_: java.nio.file.InvalidPathException) {
          continue
        }
        if (Files.isRegularFile(onPath) && Files.isExecutable(onPath))
          return onPath
      }
      return null
    }

    /** Rider's own .NET runtime (the inspector runs on .NET 8 or later), null in other IDEs. */
    fun bundledDotnet(): Path? {
      val host = Path.of(PathManager.getHomePath(), "lib", "ReSharperHost")
      if (!Files.isDirectory(host))
        return null
      val name = if (SystemInfo.isWindows) "dotnet.exe" else "dotnet"
      Files.list(host).use { platforms ->
        for (platform in platforms) {
          val dotnet = platform.resolve("dotnet").resolve(name)
          if (Files.isRegularFile(dotnet) && Files.isExecutable(dotnet))
            return dotnet
        }
      }
      return null
    }
  }
}
