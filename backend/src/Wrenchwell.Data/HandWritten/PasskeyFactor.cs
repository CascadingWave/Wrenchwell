using Microsoft.EntityFrameworkCore;

namespace Wrenchwell.Data.Entities
{
    /// <summary>
    /// app.passkey columns added by M026 (Run 2, C-02 passkeys; decision D3): what the registration ceremony reported.
    /// The user handle is derived, not stored.
    /// </summary>
    public partial class Passkey
    {
        /// <summary>The transports the authenticator reported (for example usb, nfc, ble, internal, hybrid); empty when none.</summary>
        public string[] Transports { get; set; } = [];

        /// <summary>The authenticator's AAGUID; null when the authenticator sent none.</summary>
        public Guid? Aaguid { get; set; }

        /// <summary>The credential may be backed up (synced) by the authenticator (WebAuthn flag BE).</summary>
        public bool BackupEligible { get; set; }

        /// <summary>The credential was backed up at registration (WebAuthn flag BS).</summary>
        public bool BackedUp { get; set; }

        /// <summary>User verification was performed at registration (WebAuthn flag UV).</summary>
        public bool UvInitialized { get; set; }
    }
}

namespace Wrenchwell.Data
{
    using Wrenchwell.Data.Entities;

    /// <summary>Mapping of the M026 passkey columns (hand-written, never in the generated files).</summary>
    public static class HandWrittenModelC02
    {
        public static void Configure(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Passkey>(e =>
            {
                e.Property(x => x.Transports).HasColumnName("transports").HasColumnType("text[]");
                e.Property(x => x.Aaguid).HasColumnName("aaguid").HasColumnType("uuid");
                e.Property(x => x.BackupEligible).HasColumnName("backup_eligible").HasColumnType("boolean");
                e.Property(x => x.BackedUp).HasColumnName("backed_up").HasColumnType("boolean");
                e.Property(x => x.UvInitialized).HasColumnName("uv_initialized").HasColumnType("boolean");
                e.HasIndex(x => x.CredentialId).IsUnique().HasDatabaseName("ux_passkey_credential_global");
            });
        }
    }
}
