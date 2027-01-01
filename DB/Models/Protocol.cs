namespace DB.Models;

/// <summary>
/// Protocol a captured login attempt came from.
/// </summary>
public enum Protocol
{
    Ssh,
    Http,
    Ftp,
    Telnet,
    Pop3,
    Smtp,
    Imap,
    Mqtt,
}
