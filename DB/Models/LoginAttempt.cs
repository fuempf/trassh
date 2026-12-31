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

    /// <summary>Resolved country name (or code), filled asynchronously. Null = unresolved/unknown.</summary>
    public String? Country { get; set; }

    /// <summary>Resolved city name, filled asynchronously. Null = unresolved/unknown.</summary>
    public String? City { get; set; }

    /// <summary>Latitude of the resolved location, filled asynchronously. Null = unresolved/no coordinate.</summary>
    public Double? Latitude { get; set; }

    /// <summary>Longitude of the resolved location, filled asynchronously. Null = unresolved/no coordinate.</summary>
    public Double? Longitude { get; set; }
}