package lsmsgpack.explorer

import com.intellij.openapi.extensions.ExtensionPointName
import com.intellij.testFramework.TestApplicationManager
import com.intellij.xdebugger.impl.collection.visualizer.XDebuggerNodeLinkActionProvider
import com.jetbrains.rider.debugger.shared.RiderDebuggerLinkProvider
import org.junit.Assert.assertTrue
import org.junit.Test

/** A value shows the first provider's link only: ours has to come before Rider's Explore of collections. */
class NodeLinkProviderTest {
  @Test
  fun oursComesFirst() {
    TestApplicationManager.getInstance()
    val providers = ExtensionPointName.create<XDebuggerNodeLinkActionProvider>("com.intellij.xdebugger.nodeLinkActionProvider").extensionList
    println("Link providers: " + providers.joinToString { it.javaClass.name })
    assertTrue(providers.joinToString { it.javaClass.name }, providers.firstOrNull() is MsgPackNodeLinkProvider)
  }

  /** Rider's .NET values (Variables, Watches, hover popups) get the first link of rider.debugger.link.provider: ours, before Rider's Explore. */
  @Test
  fun oursComesFirstInRider() {
    TestApplicationManager.getInstance()
    val providers = ExtensionPointName.create<RiderDebuggerLinkProvider>("com.intellij.rider.debugger.link.provider").extensionList
    println("Rider link providers: " + providers.joinToString { it.javaClass.name })
    assertTrue(providers.joinToString { it.javaClass.name }, providers.firstOrNull() is RiderMsgPackLinkProvider)
    assertTrue("Rider's values get their links from Rider", MsgPackLink.inRider)
  }
}
