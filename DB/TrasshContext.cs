using System;
using System.Collections.Generic;
using DB.Models;
using Microsoft.EntityFrameworkCore;

namespace DB;

public partial class TrasshContext : DbContext
{

    public required DbSet<LoginAttempt> LoginAttempts { get; set; }


    public TrasshContext(DbContextOptions<TrasshContext> options)
        : base(options)
    {
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<LoginAttempt>(entity =>
        {
            // Store the protocol as readable text; backfilled rows default to Ssh.
            entity.Property(e => e.Protocol)
                .HasConversion<string>()
                .HasDefaultValue(Protocol.Ssh);
            entity.HasIndex(e => new { e.Protocol, e.Timestamp });
        });

        OnModelCreatingPartial(modelBuilder);
    }

    partial void OnModelCreatingPartial(ModelBuilder modelBuilder);
}
