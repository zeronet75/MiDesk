// Copyright (c) 2026 Juan Ramon Martin <zerotools@hotmail.com>
// Licencia MIT. Ver el fichero LICENSE en la raiz del proyecto.

namespace MiDesk.Services;

public sealed class HelloInfo { public string Id { get; set; } = ""; public string Alias { get; set; } = ""; }
public sealed class ChallengeInfo
{
    public string Salt { get; set; } = "";
    public bool NeedPassword { get; set; }
    public bool NeedTwoFactor { get; set; }
}
public sealed class AuthInfo { public string Hash { get; set; } = ""; public string Code { get; set; } = ""; }
public sealed class PrivacyMsg { public bool Enabled { get; set; } }

public sealed class TunnelOpenMsg
{
    public string Id { get; set; } = "";
    public string Host { get; set; } = "";
    public int Port { get; set; }
}
public sealed class TunnelIdMsg { public string Id { get; set; } = ""; }
public sealed class TunnelDataMsg { public string Id { get; set; } = ""; }
public sealed class WgRequestMsg
{
    public string PublicKey { get; set; } = "";
    public int Port { get; set; } = 51821;
}
public sealed class WgReplyMsg
{
    public string PublicKey { get; set; } = "";
    public string Endpoint { get; set; } = "";
    public int Port { get; set; }
    public string Error { get; set; } = "";
}
public sealed class TunnelErrorMsg
{
    public string Id { get; set; } = "";
    public string Message { get; set; } = "";
}
public sealed class ShellMsg
{
    public string Text { get; set; } = "";
    public string Shell { get; set; } = "cmd";
}
public sealed class ShellOutputMsg { public string Text { get; set; } = ""; }

public sealed class AudioFormatMsg
{
    public int Rate { get; set; } = 48000;
    public int Bits { get; set; } = 16;
    public int Channels { get; set; } = 2;
}

public sealed class AudioPacket
{
    public long TimestampMs { get; set; }
    public long Sequence { get; set; }
}

public sealed class WhiteboardStroke
{
    public double[][] Points { get; set; } = Array.Empty<double[]>();
    public string Color { get; set; } = "#E5484D";
    public double Width { get; set; } = 2;
}

public sealed class SystemActionMsg { public string Action { get; set; } = ""; }

public sealed class SystemActionResult
{
    public string Action { get; set; } = "";
    public bool Ok { get; set; }
    public string Message { get; set; } = "";
}
public sealed class RejectInfo { public string Reason { get; set; } = ""; }
public sealed class AcceptedInfo
{
    public Permissions Permissions { get; set; } = new();
    public string Id { get; set; } = "";
    public string Alias { get; set; } = "";
    public string Name { get; set; } = "";
}
public sealed class FrameInfo { public int Monitor { get; set; } public int Width { get; set; } public int Height { get; set; } }
public sealed class ChatMsg { public string Text { get; set; } = ""; }
public sealed class CursorVisibleMsg { public bool Visible { get; set; } = true; }
public sealed class FileStartDto
{
    public string Name { get; set; } = "";
    public long Size { get; set; }
    public bool Clipboard { get; set; }
    public bool Print { get; set; }
    /// <summary>
    /// Clave estable del contenido (nombre, tamaño y primeros 64 KiB) para reanudar
    /// una transferencia cortada. Vacía en clientes antiguos: se transfiere desde cero.
    /// </summary>
    public string ResumeKey { get; set; } = "";
}
public sealed class FileChunkDto { public long Offset { get; set; } }
public sealed class FileRequestDto { public string Path { get; set; } = ""; }
public sealed class ReverseTunnelStartMsg
{
    public string Id { get; set; } = "";
    public int ListenPort { get; set; }
}
public sealed class ReverseTunnelErrorMsg
{
    public string Id { get; set; } = "";
    public string Message { get; set; } = "";
}
public sealed class InputEvent
{
    public string Kind { get; set; } = "";
    public double X { get; set; }
    public double Y { get; set; }
    public string Button { get; set; } = "left";
    public int Delta { get; set; }
    public int Vk { get; set; }
    public bool Down { get; set; }
}
public sealed class MonitorDto { public int Index { get; set; } public string Name { get; set; } = ""; public int Width { get; set; } public int Height { get; set; } }

public sealed class QualityInfo
{
    public int JpegQuality { get; set; }
    public int Fps { get; set; }
}
