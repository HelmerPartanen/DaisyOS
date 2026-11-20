using System;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Wayland.Server;
using Avalonia.Wayland.Server.Persistent;

namespace Avalonia.Wayland;

partial class PopupImpl
{
    private new sealed class Sink : WindowBaseImpl.Sink, IWXdgPopupEventSink
    {
        private new PopupImpl Parent => (PopupImpl)base.Parent;
        private WaylandSurfaceCreateResult<WXdgPopupProxy>? _handle;
        private WXdgPopupProxy? _surfaceProxy;

        public Sink(PopupImpl parent) : base(parent)
        {
            // Worker→UI sink calls (OnPointerEnter, OnPopupConfigure, etc.)
            // are invoked from the worker thread; wrap ourselves in a UI-
            // thread proxy so they marshal onto the dispatcher.
            var sinkProxy = new WXdgPopupEventSinkProxy(this, WaylandMarshallers.UIThread);

            // The xdg_popup parent is the direct parent surface (toplevel
            // or another popup). The compositor uses parent-relative
            // coordinates and is free to reposition the popup; chaining
            // through the real visual hierarchy lets it constrain each
            // link's anchor rect against its direct parent.
            var parentProxy = Parent._parent.SurfaceProxy
                ?? throw new InvalidOperationException(
                    "Cannot create popup: parent surface has not been mapped yet.");

            _handle = Parent._workerClient.CreatePopupHandle(sinkProxy, parentProxy);
            _surfaceProxy = _handle.Proxy;
            Parent._handle = _handle;
            Parent._surfaceProxy = _surfaceProxy;

            // Opaque tooltip cards have no menu gutter. Their transparent
            // rounded corners must not receive the menu's compositor blur.
            var content = (Parent.InputRoot?.FocusRoot as PopupRoot)?.Content as Control;
            _surfaceProxy.SetMaterialBlurEnabled(UsesMaterialBlur(content), content is null ? 14 : WaylandPopup.GetMaterialCornerRadius(content));

            // Replay the cached positioner (if Show was called after
            // UpdatePositioner — common Avalonia ordering) so the worker
            // can attach the popup as soon as the parent is mapped.
            if (Parent._lastPositioner is { } pos)
                _surfaceProxy.UpdatePositioner(pos);

            // Re-apply cursor (defaults to Arrow on a fresh worker WSurface).
            if (Parent.CurrentCursor is not null)
                Parent.ApplyCurrentCursor(_surfaceProxy);
        }

        protected override void DisconnectFromSurface()
        {
            var proxy = Parent._surfaceProxy;
            Parent._handle = null;
            Parent._surfaceProxy = null;
            proxy?.Disconnect();
        }

        public void OnPopupConfigure(XdgPopupConfigureBatch batch)
        {
            // Marshalled to UI thread by WXdgPopupEventSinkProxy.
            if (IsDisposed)
                return;

            // The compositor's suggested size is intentionally IGNORED
            // for now: per xdg_surface.configure, this is a *suggested*
            // surface change, and the framework's positioner-supplied
            // size is the authoritative one we use for layout. The
            // worker→UI plumbing is kept because we may want to revisit
            // this for compositor-driven shrink-to-fit behaviour.
            if (batch.Width > 0 && batch.Height > 0)
                Parent.ConfiguredBounds = new Rect(batch.X, batch.Y, batch.Width, batch.Height);

            // Ack the configure on next commit.
            _surfaceProxy?.SetPendingAckSerial(batch.Serial);
        }

        public void OnPopupDone()
        {
            // Compositor dismissed the popup (click outside, parent
            // unmapped, etc.). xdg-shell forbids any further use of the
            // xdg_popup object after popup_done; treat this as a close
            // and let Dispose tear it down.
            if (IsDisposed)
                return;
            Parent.Dispose();
        }
    }
}
