// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Platform.Storage;
using Avalonia.X11.Clipboard;
using static Avalonia.X11.XLib;

namespace Avalonia.X11
{
    internal partial class X11Window
    {
        private IntPtr _xdndSource;
        private int _xdndVersion = 5;
        private bool _xdndAccepted;
        private bool _xdndEnterSent;
        private Point _xdndLastPoint;
        private DragDropEffects _xdndEffects;

        private IntPtr _xdndAwareAtom;
        private IntPtr _xdndSelectionAtom;
        private IntPtr _xdndTextUriListAtom;
        private IntPtr _xdndEnterAtom;
        private IntPtr _xdndPositionAtom;
        private IntPtr _xdndStatusAtom;
        private IntPtr _xdndLeaveAtom;
        private IntPtr _xdndDropAtom;
        private IntPtr _xdndFinishedAtom;
        private IntPtr _xdndTypeListAtom;
        private IntPtr _xdndActionCopyAtom;
        private IntPtr _xdndActionMoveAtom;
        private IntPtr _xdndActionLinkAtom;

        private void InitializeXdnd()
        {
            if (_handle == IntPtr.Zero || _overrideRedirect)
                return;

            _xdndAwareAtom = _x11.Atoms.GetAtom("XdndAware");
            _xdndSelectionAtom = _x11.Atoms.GetAtom("XdndSelection");
            _xdndTextUriListAtom = _x11.Atoms.GetAtom("text/uri-list");
            _xdndEnterAtom = _x11.Atoms.GetAtom("XdndEnter");
            _xdndPositionAtom = _x11.Atoms.GetAtom("XdndPosition");
            _xdndStatusAtom = _x11.Atoms.GetAtom("XdndStatus");
            _xdndLeaveAtom = _x11.Atoms.GetAtom("XdndLeave");
            _xdndDropAtom = _x11.Atoms.GetAtom("XdndDrop");
            _xdndFinishedAtom = _x11.Atoms.GetAtom("XdndFinished");
            _xdndTypeListAtom = _x11.Atoms.GetAtom("XdndTypeList");
            _xdndActionCopyAtom = _x11.Atoms.GetAtom("XdndActionCopy");
            _xdndActionMoveAtom = _x11.Atoms.GetAtom("XdndActionMove");
            _xdndActionLinkAtom = _x11.Atoms.GetAtom("XdndActionLink");

            var version = (IntPtr)5;
            XChangeProperty(_x11.Display, _handle, _xdndAwareAtom, _x11.Atoms.ATOM, 32,
                PropertyMode.Replace, ref version, 1);
        }

        private bool IsXdndMessageType(IntPtr messageType)
            => messageType != IntPtr.Zero && _xdndEnterAtom != IntPtr.Zero &&
               (messageType == _xdndEnterAtom || messageType == _xdndPositionAtom ||
                messageType == _xdndLeaveAtom || messageType == _xdndDropAtom);

        private void HandleXdndClientMessage(XClientMessageEvent cm)
        {
            if (cm.message_type == _xdndEnterAtom)
                HandleXdndEnter(cm);
            else if (cm.message_type == _xdndPositionAtom)
                HandleXdndPosition(cm);
            else if (cm.message_type == _xdndLeaveAtom)
                HandleXdndLeave(cm);
            else if (cm.message_type == _xdndDropAtom)
                HandleXdndDrop(cm);
        }

        private void HandleXdndEnter(XClientMessageEvent cm)
        {
            if (_overrideRedirect || _handle == IntPtr.Zero)
                return;

            var source = cm.ptr1;
            if (source == IntPtr.Zero || source == _handle)
                return;

            var l1 = cm.ptr2.ToInt64();
            var version = (int)((l1 >> 24) & 0xff);
            if (version > 5)
                return;

            var moreThanThree = (l1 & 1) != 0;
            var accepted = cm.ptr3 == _xdndTextUriListAtom ||
                           cm.ptr4 == _xdndTextUriListAtom ||
                           cm.ptr5 == _xdndTextUriListAtom;

            if (!accepted && moreThanThree)
            {
                var types = XGetWindowPropertyAsIntPtrArray(_x11.Display, source,
                    _xdndTypeListAtom, _x11.Atoms.ATOM);
                accepted = types != null && types.Any(t => t == _xdndTextUriListAtom);
            }

            ResetXdndState();
            _xdndSource = source;
            _xdndVersion = version;
            _xdndAccepted = accepted;
        }

        private void HandleXdndPosition(XClientMessageEvent cm)
        {
            if (_overrideRedirect || _handle == IntPtr.Zero)
                return;

            var source = cm.ptr1;
            if (source == IntPtr.Zero || source != _xdndSource || !_xdndAccepted)
            {
                SendXdndStatus(source, false, DragDropEffects.None);
                return;
            }

            // XdndPosition data.l[2] = (x_root << 16) | y_root (signed 16-bit values)
            var packed = cm.ptr3.ToInt64();
            var rootX = (short)((packed >> 16) & 0xffff);
            var rootY = (short)(packed & 0xffff);

            int clientX = 0, clientY = 0;
            if (!XTranslateCoordinates(_x11.Display, _x11.RootWindow, _handle,
                    rootX, rootY, out clientX, out clientY, out _))
            {
                clientX = 0;
                clientY = 0;
            }

            _xdndLastPoint = new Point(clientX, clientY);
            var requested = ActionAtomToXdndEffects(cm.ptr5);

            using var placeholder = CreateXdndPlaceholderTransfer();
            var type = _xdndEnterSent ? RawDragEventType.DragOver : RawDragEventType.DragEnter;
            _xdndEnterSent = true;

            var effects = RaiseXdndDragEvent(type, _xdndLastPoint, placeholder, requested);
            _xdndEffects = effects;
            SendXdndStatus(source, effects != DragDropEffects.None, effects);
        }

        private void HandleXdndLeave(XClientMessageEvent cm)
        {
            if (_overrideRedirect || _handle == IntPtr.Zero)
                return;

            if (cm.ptr1 != _xdndSource)
                return;

            if (_xdndEnterSent)
            {
                using var placeholder = CreateXdndPlaceholderTransfer();
                RaiseXdndDragEvent(RawDragEventType.DragLeave, _xdndLastPoint,
                    placeholder, DragDropEffects.None);
            }

            ResetXdndState();
        }

        private void HandleXdndDrop(XClientMessageEvent cm)
        {
            if (_overrideRedirect || _handle == IntPtr.Zero)
                return;

            var source = cm.ptr1;
            var time = cm.ptr3;
            var accepted = _xdndAccepted && source == _xdndSource;
            var version = _xdndVersion;
            var lastPoint = _xdndLastPoint;
            var enterSent = _xdndEnterSent;
            var lastEffects = _xdndEffects;

            ResetXdndState();

            if (!accepted)
            {
                SendXdndFinished(source, version, false, DragDropEffects.None);
                return;
            }

            _ = CompleteXdndDropAsync(source, time, lastPoint, enterSent, lastEffects, version);
        }

        private async Task CompleteXdndDropAsync(IntPtr source, IntPtr time, Point lastPoint,
            bool enterSent, DragDropEffects lastEffects, int version)
        {
            var dropEffects = DragDropEffects.None;

            try
            {
                IStorageItem[] files = [];
                using (var session = new ClipboardReadSession(_platform, _xdndSelectionAtom))
                {
                    var result = await session.SendDataRequest(_xdndTextUriListAtom, time)
                        .ConfigureAwait(true);

                    if (result != null &&
                        (result.TypeAtom == _xdndTextUriListAtom ||
                         result.TypeAtom == _x11.Atoms.UTF8_STRING))
                    {
                        files = ClipboardUriListHelper.Utf8BytesToFileUriList(result.AsBytes());
                    }
                }

                if (files.Length > 0 && _handle != IntPtr.Zero && _inputRoot is not null && !_cleaningUp)
                {
                    using var transfer = new DataTransfer();
                    foreach (var file in files)
                        transfer.Add(DataTransferItem.CreateFile(file));

                    var requested = lastEffects == DragDropEffects.None
                        ? DragDropEffects.Copy
                        : lastEffects;

                    if (!enterSent)
                    {
                        RaiseXdndDragEvent(RawDragEventType.DragEnter, lastPoint, transfer, requested);
                        RaiseXdndDragEvent(RawDragEventType.DragOver, lastPoint, transfer, requested);
                    }

                    dropEffects = RaiseXdndDragEvent(RawDragEventType.Drop, lastPoint,
                        transfer, requested);
                }
                else if (enterSent && _handle != IntPtr.Zero)
                {
                    using var placeholder = CreateXdndPlaceholderTransfer();
                    RaiseXdndDragEvent(RawDragEventType.DragLeave, lastPoint,
                        placeholder, DragDropEffects.None);
                }
            }
            catch
            {
                dropEffects = DragDropEffects.None;
            }
            finally
            {
                SendXdndFinished(source, version, dropEffects != DragDropEffects.None, dropEffects);
            }
        }

        private DragDropEffects RaiseXdndDragEvent(RawDragEventType type, Point physicalLocation,
            IDataTransfer transfer, DragDropEffects effects)
        {
            if (_inputRoot is null || _handle == IntPtr.Zero || _cleaningUp)
                return DragDropEffects.None;

            var scaling = RenderScaling;
            if (scaling <= 0)
                scaling = 1;

            var args = new RawDragEvent(
                DragDropDevice.Instance,
                type,
                _inputRoot,
                new Point(physicalLocation.X / scaling, physicalLocation.Y / scaling),
                transfer,
                effects,
                RawInputModifiers.None);

            DispatchInput(args);
            return args.Effects;
        }

        private static DataTransfer CreateXdndPlaceholderTransfer()
        {
            var transfer = new DataTransfer();
            transfer.Add(DataTransferItem.Create(DataFormat.File, static () => (IStorageItem?)null));
            return transfer;
        }

        private DragDropEffects ActionAtomToXdndEffects(IntPtr action)
        {
            if (action == _xdndActionMoveAtom)
                return DragDropEffects.Move;
            if (action == _xdndActionLinkAtom)
                return DragDropEffects.Link;
            return DragDropEffects.Copy;
        }

        private IntPtr XdndEffectsToAction(DragDropEffects effects)
        {
            if ((effects & DragDropEffects.Copy) != 0)
                return _xdndActionCopyAtom;
            if ((effects & DragDropEffects.Move) != 0)
                return _xdndActionMoveAtom;
            if ((effects & DragDropEffects.Link) != 0)
                return _xdndActionLinkAtom;
            return IntPtr.Zero;
        }

        private void SendXdndStatus(IntPtr source, bool accepted, DragDropEffects effects)
        {
            if (source == IntPtr.Zero || source == _handle || _xdndStatusAtom == IntPtr.Zero)
                return;

            SendXdndMessage(source, _xdndStatusAtom,
                _handle,
                accepted ? (IntPtr)1 : IntPtr.Zero,
                IntPtr.Zero,
                IntPtr.Zero,
                accepted ? XdndEffectsToAction(effects) : IntPtr.Zero);
        }

        private void SendXdndFinished(IntPtr source, int version, bool accepted, DragDropEffects effects)
        {
            if (version < 5 || source == IntPtr.Zero || source == _handle ||
                _xdndFinishedAtom == IntPtr.Zero)
                return;

            SendXdndMessage(source, _xdndFinishedAtom,
                _handle,
                accepted ? (IntPtr)1 : IntPtr.Zero,
                accepted ? XdndEffectsToAction(effects) : IntPtr.Zero,
                IntPtr.Zero,
                IntPtr.Zero);
        }

        private void SendXdndMessage(IntPtr targetWindow, IntPtr messageType,
            IntPtr l0, IntPtr l1, IntPtr l2, IntPtr l3, IntPtr l4)
        {
            if (targetWindow == IntPtr.Zero || _x11.Display == IntPtr.Zero)
                return;

            var xev = new XEvent
            {
                ClientMessageEvent =
                {
                    type = XEventName.ClientMessage,
                    send_event = 1,
                    display = _x11.Display,
                    window = targetWindow,
                    message_type = messageType,
                    format = 32,
                    ptr1 = l0,
                    ptr2 = l1,
                    ptr3 = l2,
                    ptr4 = l3,
                    ptr5 = l4
                }
            };

            XSendEvent(_x11.Display, targetWindow, false,
                new IntPtr((int)EventMask.NoEventMask), ref xev);
            XFlush(_x11.Display);
        }

        private void ResetXdndState()
        {
            _xdndSource = IntPtr.Zero;
            _xdndVersion = 5;
            _xdndAccepted = false;
            _xdndEnterSent = false;
            _xdndLastPoint = default;
            _xdndEffects = DragDropEffects.None;
        }
    }
}
