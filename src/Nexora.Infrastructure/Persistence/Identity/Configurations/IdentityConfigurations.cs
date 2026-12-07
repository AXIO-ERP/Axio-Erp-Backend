using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

using Nexora.Domain.Identity;
using Nexora.Infrastructure.Identity;

namespace Nexora.Infrastructure.Persistence.Identity.Configurations;

internal sealed class ApplicationUserConfiguration : IEntityTypeConfiguration<ApplicationUser>
{
    public void Configure(EntityTypeBuilder<ApplicationUser> b)
    {
        b.ToTable("Users");                                       // identity.Users

        b.Property(u => u.Email).HasMaxLength(256).IsRequired();
        b.Property(u => u.FullName).HasMaxLength(200).IsRequired();
        b.Property(u => u.IsActive).HasDefaultValue(true);
        b.Property(u => u.IsDeleted).HasDefaultValue(false);

        // Schema v2: UX_Users_Email, filtered so a soft-deleted user's e-mail can be reused.
        b.HasIndex(u => u.Email).IsUnique().HasDatabaseName("UX_Users_Email").HasFilter("[IsDeleted] = 0");

        b.HasQueryFilter(u => !u.IsDeleted);
        b.Ignore(u => u.DomainEvents);

        b.HasMany(u => u.UserRoles).WithOne().HasForeignKey(ur => ur.UserId).OnDelete(DeleteBehavior.Cascade);
        b.HasMany(u => u.UserScopes).WithOne().HasForeignKey(us => us.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class RoleConfiguration : IEntityTypeConfiguration<Role>
{
    public void Configure(EntityTypeBuilder<Role> b)
    {
        b.ToTable("Roles");
        b.HasKey(r => r.Id);
        b.Property(r => r.Id).ValueGeneratedOnAdd();              // int IDENTITY
        b.Property(r => r.Name).HasMaxLength(Role.NameMaxLength).IsRequired();
        b.HasIndex(r => new { r.Name, r.CompanyId }).IsUnique();

        b.Ignore(r => r.DomainEvents);
        b.HasMany(r => r.Permissions).WithOne().HasForeignKey(rp => rp.RoleId).OnDelete(DeleteBehavior.Cascade);
        b.Navigation(r => r.Permissions).UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

internal sealed class PermissionConfiguration : IEntityTypeConfiguration<Permission>
{
    public void Configure(EntityTypeBuilder<Permission> b)
    {
        b.ToTable("Permissions");
        b.HasKey(p => p.Id);
        b.Property(p => p.Id).ValueGeneratedOnAdd();
        b.Property(p => p.Code).HasMaxLength(Permission.CodeMaxLength).IsRequired();
        b.HasIndex(p => p.Code).IsUnique();
    }
}

internal sealed class RolePermissionConfiguration : IEntityTypeConfiguration<RolePermission>
{
    public void Configure(EntityTypeBuilder<RolePermission> b)
    {
        b.ToTable("RolePermissions");
        b.HasKey(rp => new { rp.RoleId, rp.PermissionId });
        b.HasOne<Permission>().WithMany().HasForeignKey(rp => rp.PermissionId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class UserRoleConfiguration : IEntityTypeConfiguration<UserRole>
{
    public void Configure(EntityTypeBuilder<UserRole> b)
    {
        b.ToTable("UserRoles");
        b.HasKey(ur => new { ur.UserId, ur.RoleId });
        b.HasOne<Role>().WithMany().HasForeignKey(ur => ur.RoleId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class UserScopeConfiguration : IEntityTypeConfiguration<UserScope>
{
    public void Configure(EntityTypeBuilder<UserScope> b)
    {
        b.ToTable("UserScopes");
        b.HasKey(us => new { us.UserId, us.ScopeCode });
        b.Property(us => us.ScopeCode).HasMaxLength(50).IsRequired();
    }
}

internal sealed class UserPermissionExceptionConfiguration : IEntityTypeConfiguration<UserPermissionException>
{
    public void Configure(EntityTypeBuilder<UserPermissionException> b)
    {
        b.ToTable(t => t.HasCheckConstraint("CK_UserPermissionExceptions_Effect", "[Effect] IN (0, 1)"));

        b.HasKey(e => e.Id);
        b.Property(e => e.Id).ValueGeneratedNever();              // the domain assigns a sequential GUID

        b.Property(e => e.Effect).HasConversion<byte>();
        b.Property(e => e.Reason).HasMaxLength(UserPermissionException.ReasonMaxLength).IsRequired();

        // One current exception per user/permission pair. An expired row still occupies the pair (update or delete it).
        b.HasIndex(e => new { e.UserId, e.PermissionId })
            .IsUnique()
            .HasDatabaseName("UX_UserPermissionExceptions_UserId_PermissionId");

        b.HasIndex(e => e.UserId).HasDatabaseName("IX_UserPermissionExceptions_UserId");
        b.HasIndex(e => e.PermissionId).HasDatabaseName("IX_UserPermissionExceptions_PermissionId");
        b.HasIndex(e => e.CreatedByUserId).HasDatabaseName("IX_UserPermissionExceptions_CreatedByUserId");
        b.HasIndex(e => e.ModifiedByUserId).HasDatabaseName("IX_UserPermissionExceptions_ModifiedByUserId");

        // No cascades: removing a user or a permission must not silently erase security history.
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(e => e.UserId).OnDelete(DeleteBehavior.NoAction);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(e => e.CreatedByUserId).OnDelete(DeleteBehavior.NoAction);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(e => e.ModifiedByUserId).OnDelete(DeleteBehavior.NoAction);
        b.HasOne<Permission>().WithMany().HasForeignKey(e => e.PermissionId).OnDelete(DeleteBehavior.NoAction);
    }
}

internal sealed class RefreshTokenConfiguration : IEntityTypeConfiguration<RefreshToken>
{
    public void Configure(EntityTypeBuilder<RefreshToken> b)
    {
        b.ToTable("RefreshTokens");
        b.HasKey(t => t.Id);
        b.Property(t => t.Id).ValueGeneratedNever();              // the domain assigns a sequential GUID

        b.Property(t => t.TokenHash).HasMaxLength(200).IsRequired();
        b.Property(t => t.CreatedByIp).HasMaxLength(45);

        // Redeeming a token = UPDATE ... WHERE Id = @id AND RevokedAtUtc IS NULL.
        // Of two simultaneous redemptions exactly one updates a row; the other gets DbUpdateConcurrencyException.
        b.Property(t => t.RevokedAtUtc).IsConcurrencyToken();

        b.HasIndex(t => t.TokenHash).IsUnique().HasDatabaseName("UX_RefreshTokens_TokenHash");
        b.HasIndex(t => new { t.UserId, t.ExpiresAtUtc });

        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(t => t.UserId).OnDelete(DeleteBehavior.NoAction);
        b.HasOne<RefreshToken>().WithMany().HasForeignKey(t => t.ReplacedByTokenId).OnDelete(DeleteBehavior.NoAction);
    }
}