using System.ComponentModel.DataAnnotations;
using System.Net;

namespace DB.Models;

public class LoginAttempt
{
    [Key]
    public required Guid ID { get; set; }
    public required String Username { get; set; }
    public required String Password { get; set; }

    public required IPAddress IPAddress { get; set; }

    public required DateTime Timestamp { get; set; }

    public required Protocol Protocol { get; set; }

}