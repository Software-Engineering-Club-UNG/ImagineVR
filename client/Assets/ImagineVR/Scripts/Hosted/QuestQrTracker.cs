using System;
using System.Text;
using UnityEngine.XR.OpenXR.NativeTypes;
using static UnityEngine.XR.OpenXR.NativeTypes.OpenXRNativeApi;

namespace ImagineVR
{
    /// <summary>Reads decoded QR marker data from OpenXR. Each scan owns its context and any outstanding future.</summary>
    internal sealed unsafe class QuestQrTracker
    {
        internal const string Permission = "com.oculus.permission.USE_SCENE";
        internal const string Extensions = "XR_EXT_future XR_EXT_spatial_entity XR_EXT_spatial_marker_tracking";

        const int MaxMarkers = 64, MaxPayload = 512;
        const XrSpatialCapabilityEXT Qr = XrSpatialCapabilityEXT.MarkerTrackingQRCode;
        const XrSpatialComponentTypeEXT Marker = XrSpatialComponentTypeEXT.Marker;

        readonly ulong _instance, _system, _session;
        ulong _context, _pending;
        double _next;
        bool _scanning;

        internal QuestQrTracker(ulong instance, ulong system, ulong session) =>
            (_instance, _system, _session) = (instance, system, session);

        internal bool Start(out string failure)
        {
            Stop();
            failure = null;
            try
            {
                XrResult result = xrEnumerateSpatialCapabilitiesEXT(_instance, _system, 0, out uint count, null);
                if (!result.IsSuccess() || count == 0 || count > MaxMarkers)
                    return Fail(result, out failure);
                XrSpatialCapabilityEXT* offered = stackalloc XrSpatialCapabilityEXT[(int)count];
                result = xrEnumerateSpatialCapabilitiesEXT(_instance, _system, count, out count, offered);
                if (!result.IsSuccess()) return Fail(result, out failure);

                bool supported = false;
                for (int i = 0; i < count; i++) supported |= offered[i] == Qr;
                if (!supported) return Fail(XrResult.FunctionUnsupported, out failure);

                XrSpatialComponentTypeEXT marker = Marker;
                var qr = new XrSpatialCapabilityConfigurationQrCodeEXT(1, &marker);
                var header = (XrSpatialCapabilityConfigurationBaseHeaderEXT*)&qr;
                var info = new XrSpatialContextCreateInfoEXT(1, &header);
                result = xrCreateSpatialContextAsyncEXT(_session, info, out _pending);
                if (!result.IsSuccess()) return Fail(result, out failure);
                _scanning = true;
                _next = 0;
                return true;
            }
            catch (EntryPointNotFoundException) { return Fail(XrResult.FunctionUnsupported, out failure); }
        }

        internal string Read(double now, out string failure)
        {
            failure = null;
            if (!_scanning || now < _next) return null;
            _next = now + 0.2;
            if (_pending == 0)
            {
                XrSpatialComponentTypeEXT marker = Marker;
                var snapshotInfo = new XrSpatialDiscoverySnapshotCreateInfoEXT(1, &marker);
                XrResult ask = xrCreateSpatialDiscoverySnapshotAsyncEXT(_context, snapshotInfo, out _pending);
                if (!ask.IsSuccess()) Fail(ask, out failure);
                return null;
            }

            XrResult result = xrPollFutureEXT(_instance, new XrFuturePollInfoEXT(_pending), out var poll);
            if (!result.IsSuccess()) { Fail(result, out failure); return null; }
            if (poll.state != XrFutureStateEXT.Ready) return null;

            if (_context == 0)
            {
                result = xrCreateSpatialContextCompleteEXT(_session, _pending, out var context);
                if (result.IsSuccess())
                {
                    _pending = 0;
                    result = context.futureResult;
                }
                if (result.IsSuccess()) _context = context.spatialContext;
                else Fail(result, out failure);
                return null;
            }

            // Unity supplies the current app space and predicted display time.
            var completed = xrCreateSpatialDiscoverySnapshotCompleteEXT(_context, _pending, out var snapshot);
            if (completed.IsError()) { Fail(completed.nativeStatusCode, out failure); return null; }
            _pending = 0;
            result = snapshot.futureResult;
            if (!result.IsSuccess()) { Fail(result, out failure); return null; }
            try { return CodeIn(snapshot.snapshot); }
            finally { xrDestroySpatialSnapshotEXT(snapshot.snapshot); }
        }

        static string CodeIn(ulong snapshot)
        {
            XrSpatialComponentTypeEXT marker = Marker;
            var ask = new XrSpatialComponentDataQueryConditionEXT(1, &marker);
            var result = XrSpatialComponentDataQueryResultEXT.defaultValue;
            if (!xrQuerySpatialComponentDataEXT(snapshot, ask, ref result).IsSuccess()) return null;
            uint count = result.entityIdCountOutput;
            if (count == 0 || count > MaxMarkers || result.entityStateCountOutput != count) return null;

            ulong* ids = stackalloc ulong[(int)count];
            XrSpatialEntityTrackingStateEXT* states = stackalloc XrSpatialEntityTrackingStateEXT[(int)count];
            XrSpatialMarkerDataEXT* markers = stackalloc XrSpatialMarkerDataEXT[(int)count];
            var data = new XrSpatialComponentMarkerListEXT(count, markers);
            result = new XrSpatialComponentDataQueryResultEXT(&data, count, 0, ids, count, 0, states);
            if (!xrQuerySpatialComponentDataEXT(snapshot, ask, ref result).IsSuccess()) return null;
            for (int i = 0; i < result.entityIdCountOutput && i < count; i++)
            {
                if (states[i] != XrSpatialEntityTrackingStateEXT.Tracking || markers[i].capability != Qr) continue;
                string code = TextOf(snapshot, markers[i].data);
                if (QrText.Of(code) != null) return code;
            }
            return null;
        }

        static string TextOf(ulong snapshot, XrSpatialBufferEXT data)
        {
            var ask = new XrSpatialBufferGetInfoEXT(data.bufferId);
            byte* bytes = stackalloc byte[MaxPayload];
            uint size;
            XrResult result;
            switch (data.bufferType)
            {
                case XrSpatialBufferTypeEXT.String:
                    result = xrGetSpatialBufferStringEXT(snapshot, ask, MaxPayload, out size, bytes);
                    break;
                case XrSpatialBufferTypeEXT.Uint8:
                    result = xrGetSpatialBufferUint8EXT(snapshot, ask, MaxPayload, out size, bytes);
                    break;
                default:
                    return null;
            }
            if (!result.IsSuccess() || size == 0 || size > MaxPayload) return null;
            int length = (int)size;
            if (bytes[length - 1] == 0) length--;
            return Encoding.UTF8.GetString(bytes, length);
        }

        bool Fail(XrResult result, out string failure)
        {
            Stop();
            failure = result == XrResult.PermissionInsufficient ? "Spatial data permission is off. You can still pair through Nearby computers."
                : "QR tracking is unavailable here. You can still pair through Nearby computers.";
            return false;
        }

        internal void Stop()
        {
            _scanning = false;
            if (_pending != 0) { xrCancelFutureEXT(_instance, new XrFutureCancelInfoEXT(_pending)); _pending = 0; }
            if (_context != 0) { xrDestroySpatialContextEXT(_context); _context = 0; }
        }
    }
}
