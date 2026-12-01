import org.jetbrains.intellij.platform.gradle.TestFrameworkType

plugins {
  id("java")
  id("org.jetbrains.kotlin.jvm") version "2.4.21"
  id("org.jetbrains.intellij.platform") version "2.20.1"
}

// The version of the .NET libraries and tools (CommonAssemblyInfo.cs, as Packaging.props reads it)
val repositoryRoot: File = rootDir.parentFile
val assemblyInfo: String = repositoryRoot.resolve("CommonAssemblyInfo.cs").readText()
version = Regex("""AssemblyVersion\("([^"]+)"\)""").find(assemblyInfo)!!.groupValues[1]
group = "com.github.mlsomers"

repositories {
  mavenCentral()
  intellijPlatform {
    defaultRepositories()
  }
}

// A local Rider when there is one (no download of the IDE), otherwise the Rider of platformVersion
val riderPath: String? = providers.gradleProperty("riderPath").orNull?.takeIf { file(it).isDirectory }

dependencies {
  intellijPlatform {
    if (riderPath != null)
      local(riderPath)
    else
      rider(providers.gradleProperty("platformVersion"))
    // The debugger's API (product modules: not on the classpath by themselves)
    bundledModule("intellij.platform.debugger")
    bundledModule("intellij.platform.debugger.impl")
    bundledModule("intellij.platform.debugger.impl.shared")
    bundledModule("intellij.platform.debugger.impl.ui")
    // Rider's link providers of .NET values (RiderMsgPackLinkProvider, only registered in Rider)
    bundledModule("intellij.rider.debugger.shared")
    testFramework(TestFrameworkType.Platform)
    // verifyPlugin: the checks of the Marketplace
    pluginVerifier()
  }
  testImplementation("junit:junit:4.13.2")
  testImplementation("org.opentest4j:opentest4j:1.3.0")
}

// Plain default methods in interfaces, no delegation stubs in the classes implementing the platform's Kotlin interfaces: the stubs call
// each default method (ToolWindowFactory.isApplicable, getAnchor, manage...), which the plugin verifier reports as uses of deprecated
// and experimental API
kotlin {
  compilerOptions {
    jvmDefault = org.jetbrains.kotlin.gradle.dsl.JvmDefaultMode.NO_COMPATIBILITY
  }
}

intellijPlatform {
  pluginConfiguration {
    version = project.version.toString()
    ideaVersion {
      sinceBuild = providers.gradleProperty("sinceBuild")
      untilBuild = provider { null }
    }
  }
  // verifyPlugin (downloads the IDEs into the Gradle cache): IntelliJ IDEA as the Marketplace checks it (Rider's classes are missing there,
  // lsmsgpack-rider.xml is optional) and Rider
  pluginVerification {
    // What the Marketplace rejects; the internal and experimental API of the debugger's links and actions has no public replacement
    failureLevel = listOf(
      org.jetbrains.intellij.platform.gradle.tasks.VerifyPluginTask.FailureLevel.COMPATIBILITY_PROBLEMS,
      org.jetbrains.intellij.platform.gradle.tasks.VerifyPluginTask.FailureLevel.INVALID_PLUGIN)
    ides {
      create(org.jetbrains.intellij.platform.gradle.IntelliJPlatformType.IntellijIdea, providers.gradleProperty("verifyIdeaVersion"))
      if (riderPath != null)
        local(riderPath)
      else
        create(org.jetbrains.intellij.platform.gradle.IntelliJPlatformType.Rider, providers.gradleProperty("platformVersion"))
    }
  }
  // Nothing in the settings to search for, and it starts the IDE during the build
  buildSearchableOptions = false
  instrumentCode = false
}

// The backend: the VS Code extension's inspector (LsMsgPack.Inspector over JSON lines), framework-dependent, run with Rider's own .NET runtime or the user's dotnet
val inspectorProject: File = repositoryRoot.resolve("LsMsgPackVsCode/Server/LsMsgPackInspector.csproj")
val inspectorOutput = layout.buildDirectory.dir("inspector")
val publishInspector = tasks.register<Exec>("publishInspector") {
  description = "Publishes LsMsgPackInspector (the explorer's backend) into build/inspector."
  for (project in listOf("LsMsgPackVsCode/Server", "LsMsgPack.Inspector", "LsMsgPackDebug", "LsMsgPackCore", "LsMsgPack.Lz4", "ObjectDebugger")) {
    inputs.files(fileTree(repositoryRoot.resolve(project)) {
      include("**/*.cs", "**/*.csproj", "**/*.props", "**/*.resx")
      exclude("bin/**", "obj/**")
    }).withPropertyName(project).withPathSensitivity(PathSensitivity.RELATIVE)
  }
  inputs.file(repositoryRoot.resolve("CommonAssemblyInfo.cs")).withPathSensitivity(PathSensitivity.RELATIVE)
  outputs.dir(inspectorOutput)
  val output = inspectorOutput.get().asFile
  doFirst { output.deleteRecursively() } // no files of an earlier build
  // One node, no build servers left running (16 GB of RAM on the development machine, shared with the IDEs)
  commandLine("dotnet", "publish", inspectorProject.path, "-c", "Release", "-o", output.path, "--nologo",
    "-p:DebugType=none", "-p:DebugSymbols=false", "-m:1", "-nr:false", "-p:UseSharedCompilation=false")
}

// The MCP server for AI agents (lsmsgpack-mcp, the server the VS Code extension brings): agents start it, it reads from the debugger through McpService
val mcpProject: File = repositoryRoot.resolve("LsMsgPackMcpServer/LsMsgPackMcpServer.csproj")
val mcpOutput = layout.buildDirectory.dir("mcp")
val publishMcp = tasks.register<Exec>("publishMcp") {
  description = "Publishes LsMsgPackMcpServer (lsmsgpack-mcp) into build/mcp."
  mustRunAfter(publishInspector) // one dotnet at a time: they build the same libraries
  for (project in listOf("LsMsgPackMcpServer", "LsMsgPack.Inspector", "LsMsgPackDebug", "LsMsgPackCore", "LsMsgPack.Lz4", "ObjectDebugger")) {
    inputs.files(fileTree(repositoryRoot.resolve(project)) {
      include("**/*.cs", "**/*.csproj", "**/*.props", "**/*.resx", "**/*.json")
      exclude("bin/**", "obj/**")
    }).withPropertyName(project).withPathSensitivity(PathSensitivity.RELATIVE)
  }
  inputs.file(repositoryRoot.resolve("CommonAssemblyInfo.cs")).withPathSensitivity(PathSensitivity.RELATIVE)
  outputs.dir(mcpOutput)
  val output = mcpOutput.get().asFile
  doFirst { output.deleteRecursively() }
  commandLine("dotnet", "publish", mcpProject.path, "-c", "Release", "-o", output.path, "--nologo",
    "-p:DebugType=none", "-p:DebugSymbols=false", "-m:1", "-nr:false", "-p:UseSharedCompilation=false")
}

tasks {
  prepareSandbox {
    from(publishInspector) {
      into(pluginName.map { "$it/inspector" })
    }
    from(publishMcp) {
      into(pluginName.map { "$it/mcp" })
    }
  }

  test {
    useJUnit()
    dependsOn(publishInspector, publishMcp)
    systemProperty("lsmsgpack.inspector", inspectorOutput.get().file("LsMsgPackInspector.dll").asFile.path)
    systemProperty("lsmsgpack.mcp", mcpOutput.get().file("LsMsgPackMcp.dll").asFile.path)
    systemProperty("lsmsgpack.samples", repositoryRoot.resolve("LsMsgPackVisualStudioPlugin/PluginTester").path)
    maxHeapSize = "1g"
  }
}
