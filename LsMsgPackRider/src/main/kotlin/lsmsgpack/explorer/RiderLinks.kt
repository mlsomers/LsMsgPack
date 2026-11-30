package lsmsgpack.explorer

import com.intellij.openapi.extensions.ExtensionPointName
import com.intellij.platform.debugger.impl.shared.proxy.XDebugSessionProxy
import com.intellij.xdebugger.frame.XDebuggerTreeNodeHyperlink
import com.intellij.xdebugger.frame.XValue
import com.jetbrains.rider.debugger.IDotNetValue
import com.jetbrains.rider.debugger.shared.RiderDebuggerLinkProvider
import com.jetbrains.rider.model.debuggerWorker.ObjectPropertiesProxy
import kotlinx.coroutines.CoroutineScope

/**
 * The "View as MsgPack" link after a .NET byte[] (and the other types of [DebuggerBytes.isByteType]) in Rider: the Variables, Watches and the
 * hover popup of the editor. Rider asks its link providers when it computes a value's presentation and keeps the first link, so this one goes
 * first (order="first" in lsmsgpack-rider.xml) and puts Rider's own link of the value (Explore of collections) in a menu with ours.
 */
class RiderMsgPackLinkProvider : RiderDebuggerLinkProvider {
  override suspend fun getAdditionalLink(scope: CoroutineScope, session: XDebugSessionProxy, value: XValue): XDebuggerTreeNodeHyperlink? {
    // DotNetValue (hover popups, members), DotNetNamedValue (the locals in the Variables)
    val dotNet = value as? IDotNetValue ?: return null
    // The runtime type, e.g. System.Byte[] (List`1[[System.Byte, ...]] for generics: the display name then), the declared type while there
    // are no properties yet
    val type = (dotNet.objectProperties as? ObjectPropertiesProxy)?.instanceType ?: dotNet.objectProxy.declaredType ?: return null
    if (!DebuggerBytes.isByteType(type.clrFullName, DebugLanguage.DotNet) && !DebuggerBytes.isByteType(type.displayName, DebugLanguage.DotNet))
      return null
    var other: XDebuggerTreeNodeHyperlink? = null
    for (provider in Providers.extensionList) {
      if (provider is RiderMsgPackLinkProvider)
        continue
      other = MsgPackLink.ask(provider.javaClass) { provider.getAdditionalLink(scope, session, value) }
      if (other != null)
        break
    }
    return MsgPackLink.create(session.project, value, "value", other)
  }

  private companion object {
    val Providers = ExtensionPointName.create<RiderDebuggerLinkProvider>("com.intellij.rider.debugger.link.provider")
  }
}

/** The .NET type of a value of Rider's debugger (the runtime type, else the declared one), e.g. byte[]; null for other values. Only called in Rider. */
object RiderValueTypes {
  fun typeOf(value: XValue): String? {
    val dotNet = value as? IDotNetValue ?: return null
    val type = (dotNet.objectProperties as? ObjectPropertiesProxy)?.instanceType ?: dotNet.objectProxy.declaredType ?: return null
    return type.displayName.takeIf { it.isNotBlank() } ?: type.clrFullName
  }
}
