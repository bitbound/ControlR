namespace ControlR.WebRtc.Dtls;

// One RFC 5246 section 7.4.1.4 extension. Data is the extension_data field.
internal readonly record struct DtlsExtension(DtlsExtensionType Type, ReadOnlyMemory<byte> Data);
