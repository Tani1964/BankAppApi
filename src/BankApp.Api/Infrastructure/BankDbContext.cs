using BankApp.Api.Infrastructure.Identity;
using BankApp.Domain;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace BankApp.Api.Infrastructure;

public class BankDbContext(DbContextOptions<BankDbContext> options)
    : IdentityDbContext<AppUser, IdentityRole<Guid>, Guid>(options)
{
    public DbSet<Account> Accounts => Set<Account>();
    public DbSet<LedgerTransaction> Transactions => Set<LedgerTransaction>();
    public DbSet<LedgerEntry> Entries => Set<LedgerEntry>();
    public DbSet<IdempotencyRecord> IdempotencyRecords => Set<IdempotencyRecord>();
    public DbSet<Session> Sessions => Set<Session>();
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<TransactionPin> Pins => Set<TransactionPin>();
    public DbSet<AuditEvent> AuditEvents => Set<AuditEvent>();

    private static readonly DateTimeOffset SeededAt = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>One simulated cash account per currency, with fixed ids so every database agrees.</summary>
    public static Guid CashAccountId(Currency currency) =>
        new($"00000000-0000-0000-0000-{(int)currency + 1:D12}");

    protected override void ConfigureConventions(ModelConfigurationBuilder configuration)
    {
        configuration.Properties<decimal>().HavePrecision(19, Money.DecimalPlaces);

        // Stored as text, so rows are readable and reordering an enum can't change their meaning.
        configuration.Properties<Currency>().HaveConversion<string>().HaveMaxLength(3);
        configuration.Properties<AccountKind>().HaveConversion<string>().HaveMaxLength(20);
        configuration.Properties<AccountType>().HaveConversion<string>().HaveMaxLength(20);
        configuration.Properties<AccountStatus>().HaveConversion<string>().HaveMaxLength(20);
        configuration.Properties<TransactionType>().HaveConversion<string>().HaveMaxLength(20);
        configuration.Properties<EntryDirection>().HaveConversion<string>().HaveMaxLength(6);
        configuration.Properties<AuditAction>().HaveConversion<string>().HaveMaxLength(40);
    }

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        ConfigureIdentity(builder);
        ConfigureLedger(builder);

        builder.Entity<AuditEvent>(audit =>
        {
            audit.ToTable("AuditEvents");
            audit.Property(a => a.SubjectId).HasMaxLength(100);
            audit.Property(a => a.Reason).HasMaxLength(500);
            audit.HasIndex(a => a.SubjectId);
        });
    }

    private static void ConfigureIdentity(ModelBuilder builder)
    {
        builder.Entity<AppUser>(user =>
        {
            user.ToTable("Users");
            user.Property(u => u.FirstName).HasMaxLength(100);
            user.Property(u => u.LastName).HasMaxLength(100);
            // Identity checks for duplicates in code; this also stops two simultaneous registrations.
            user.HasIndex(u => u.NormalizedEmail).IsUnique();
        });
        builder.Entity<IdentityRole<Guid>>().ToTable("Roles").HasData(Identity.Roles.All.Select((name, i) =>
            new IdentityRole<Guid>
            {
                Id = new Guid($"00000000-0000-0000-0001-{i + 1:D12}"),
                Name = name,
                NormalizedName = name.ToUpperInvariant(),
                ConcurrencyStamp = name
            }));
        builder.Entity<IdentityUserRole<Guid>>().ToTable("UserRoles");
        builder.Entity<IdentityUserClaim<Guid>>().ToTable("UserClaims");
        builder.Entity<IdentityUserLogin<Guid>>().ToTable("UserLogins");
        builder.Entity<IdentityUserToken<Guid>>().ToTable("UserTokens");
        builder.Entity<IdentityRoleClaim<Guid>>().ToTable("RoleClaims");

        builder.Entity<Session>().HasOne<AppUser>().WithMany().HasForeignKey(s => s.UserId);
        builder.Entity<RefreshToken>().HasIndex(t => t.TokenHash).IsUnique();
        builder.Entity<TransactionPin>(pin =>
        {
            pin.ToTable("TransactionPins");
            pin.HasKey(p => p.UserId);
            pin.HasOne<AppUser>().WithOne().HasForeignKey<TransactionPin>(p => p.UserId);
        });
    }

    private static void ConfigureLedger(ModelBuilder builder)
    {
        builder.Entity<Account>(account =>
        {
            account.ToTable("Accounts", table =>
            {
                table.HasCheckConstraint("CK_Accounts_Balance",
                    """("Kind" = 'Customer' AND "Balance" >= 0) OR ("Kind" = 'System' AND "Balance" = 0)""");
                table.HasCheckConstraint("CK_Accounts_Owner",
                    """("Kind" = 'Customer') = ("OwnerId" IS NOT NULL AND "Type" IS NOT NULL)""");
                table.HasCheckConstraint("CK_Accounts_ClosedEmpty", """("Status" <> 'Closed' OR "Balance" = 0)""");
            });
            account.Property(a => a.Number).HasMaxLength(20);
            account.Property(a => a.Name).HasMaxLength(100);
            account.Property(a => a.Version).IsRowVersion();
            account.HasIndex(a => a.Number).IsUnique();
            account.HasIndex(a => a.OwnerId);

            // Restrict: a user with accounts can't be deleted, because their history must survive.
            account.HasOne<AppUser>().WithMany().HasForeignKey(a => a.OwnerId).OnDelete(DeleteBehavior.Restrict);
            account.HasData(Enum.GetValues<Currency>()
                .Select(currency => Account.SimulatedCash(CashAccountId(currency), currency, SeededAt)));
        });

        builder.Entity<LedgerTransaction>(transaction =>
        {
            transaction.ToTable("LedgerTransactions", table =>
            {
                table.HasCheckConstraint("CK_LedgerTransactions_Amount", """("Amount" > 0)""");
                table.HasCheckConstraint("CK_LedgerTransactions_Reversal",
                    """("Type" = 'Reversal') = ("ReversesId" IS NOT NULL)""");
            });
            transaction.Property(t => t.Reference).HasMaxLength(40);
            transaction.Property(t => t.Description).HasMaxLength(200);
            transaction.HasIndex(t => t.Reference).IsUnique();

            // Unique: whatever the code does, a transaction can only ever be reversed once.
            transaction.HasIndex(t => t.ReversesId).IsUnique();
            transaction.HasOne<LedgerTransaction>().WithOne()
                .HasForeignKey<LedgerTransaction>(t => t.ReversesId).OnDelete(DeleteBehavior.Restrict);
            transaction.HasOne<AppUser>().WithMany()
                .HasForeignKey(t => t.InitiatedBy).OnDelete(DeleteBehavior.Restrict);
            transaction.HasMany(t => t.Entries).WithOne()
                .HasForeignKey(e => e.TransactionId).OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<LedgerEntry>(entry =>
        {
            entry.ToTable("LedgerEntries", table =>
                table.HasCheckConstraint("CK_LedgerEntries_Amount", """("Amount" > 0)"""));
            entry.HasOne(e => e.Account).WithMany().HasForeignKey(e => e.AccountId).OnDelete(DeleteBehavior.Restrict);
            entry.HasIndex(e => new { e.AccountId, e.Id }); // Serves account history and reconciliation.
        });

        builder.Entity<IdempotencyRecord>(record =>
        {
            record.ToTable("IdempotencyRecords");
            record.HasKey(r => new { r.UserId, r.Key });
            record.Property(r => r.Key).HasMaxLength(100);
            record.HasOne<AppUser>().WithMany().HasForeignKey(r => r.UserId).OnDelete(DeleteBehavior.Restrict);
        });
    }
}
