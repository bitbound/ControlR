using ControlR.Web.Server.Data.Configuration;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace ControlR.Web.Server.Data;

public class AppDb : IdentityUserContext<AppUser, Guid>, IDataProtectionKeyContext
{
  // EF Core's fluent API cannot express conditional check constraints or partial unique
  // indexes. These SQL strings assume default column mapping (property name == column name).
  private static readonly string _serverKindFilter =
    $"\"{nameof(ServiceAccount.Kind)}\" = '{nameof(ServiceAccountKind.Server)}' " +
    $"AND \"{nameof(ServiceAccount.TenantId)}\" IS NULL";
  private static readonly string _tenantKindFilter =
    $"\"{nameof(ServiceAccount.Kind)}\" = '{nameof(ServiceAccountKind.Tenant)}' " +
    $"AND \"{nameof(ServiceAccount.TenantId)}\" IS NOT NULL";

  private readonly Guid? _tenantId;
  private readonly Guid? _userId;

  public AppDb(DbContextOptions<AppDb> options) : base(options)
  {
    var extension = options.FindExtension<ClaimsDbContextOptionsExtension>();
    _tenantId = extension?.Options.TenantId;
    _userId = extension?.Options.UserId;
  }

  public DbSet<AgentInstallerKey> AgentInstallerKeys { get; init; }
  public DbSet<AgentInstallerKeyUsage> AgentInstallerKeyUsages { get; init; }
  public DbSet<AuditLog> AuditLogs { get; init; }
  public DbSet<Customer> Customers { get; init; }
  public DbSet<DataProtectionKey> DataProtectionKeys { get; set; }
  public DbSet<DeviceGroupMember> DeviceGroupMembers { get; init; }
  public DbSet<DeviceGroup> DeviceGroups { get; init; }
  public DbSet<Device> Devices { get; init; }
  public DbSet<LogonToken> LogonTokens { get; init; }
  public DbSet<PermissionAssignment> PermissionAssignments { get; init; }
  public DbSet<PersonalAccessToken> PersonalAccessTokens { get; init; }
  public DbSet<ScriptDefinition> ScriptDefinitions { get; init; }
  public DbSet<ScriptFolder> ScriptFolders { get; init; }
  public DbSet<ScriptRunResult> ScriptRunResults { get; init; }
  public DbSet<ScriptRun> ScriptRuns { get; init; }
  public DbSet<ScriptSchedule> ScriptSchedules { get; init; }
  public DbSet<ScriptScheduleTarget> ScriptScheduleTargets { get; init; }
  public DbSet<ServerAlert> ServerAlerts { get; init; }
  public DbSet<ServiceAccountCredential> ServiceAccountCredentials { get; init; }
  public DbSet<ServiceAccount> ServiceAccounts { get; init; }
  public DbSet<Tag> Tags { get; init; }
  public DbSet<TenantInvite> TenantInvites { get; init; }
  public DbSet<Tenant> Tenants { get; init; }
  public DbSet<TenantSetting> TenantSettings { get; init; }
  public DbSet<UserGroupMember> UserGroupMembers { get; init; }
  public DbSet<UserGroup> UserGroups { get; init; }
  public DbSet<UserPreference> UserPreferences { get; init; }
  public DbSet<UserStorageItem> UserStorageItems { get; init; }

  internal Guid? TenantId => _tenantId;
  internal Guid? UserId => _userId;

  protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
  {
    base.ConfigureConventions(configurationBuilder);
    configurationBuilder.Conventions.Add(_ => new DateTimeOffsetConvention());
    configurationBuilder.Conventions.Add(_ => new EntityBaseConvention());
  }

  protected override void OnModelCreating(ModelBuilder builder)
  {
    base.OnModelCreating(builder);

    SeedDatabase(builder);

    ConfigurePersonalAccessTokens(builder);
    ConfigureServerAlert(builder);
    ConfigureTenant(builder);
    ConfigureDevices(builder);
    ConfigureTags(builder);
    ConfigureScripts(builder);
    ConfigureTenantSettings(builder);
    ConfigureUsers(builder);
    ConfigureUserPreferences(builder);
    ConfigureUserStorage(builder);
    ConfigureTenantInvites(builder);
    ConfigureAgentInstallerKeys(builder);
    ConfigureAgentInstallerKeyUsages(builder);
    ConfigureServiceAccounts(builder);
    ConfigureDeviceGroups(builder);
    ConfigureCustomers(builder);
    ConfigureUserGroups(builder);
    ConfigurePermissionAssignments(builder);
    ConfigureAuditLogs(builder);
    ConfigureLogonTokens(builder);
  }

  private static void ConfigureAuditLogs(ModelBuilder builder)
  {
    builder
      .Entity<AuditLog>()
      .HasIndex(x => x.OwningTenantId);

    builder
      .Entity<AuditLog>()
      .HasIndex(x => x.CreatedAt);

    builder
      .Entity<AuditLog>()
      .HasIndex(x => x.ActorPrincipalId);

    builder
      .Entity<AuditLog>()
      .HasIndex(x => x.TargetId);
  }

  private static void ConfigurePermissionAssignments(ModelBuilder builder)
  {
    // PermissionAssignments intentionally have NO tenant query filter. Server-scoped rows
    // carry a null OwningTenantId, visibility is actor-capability-dependent (server.admin
    // holders also see null-owned rows), and the rule resolver must load rows without a
    // tenant context. Tenant isolation for this table is enforced in
    // PermissionAssignmentManager via IsVisibleToTenant. Note: the manager's
    // IgnoreQueryFilters() calls on this DbSet are currently no-ops and would silently
    // bypass a filter if one were ever added here.

    builder
      .Entity<PermissionAssignment>()
      .Property(x => x.PrincipalKind)
      .HasConversion<string>()
      .HasMaxLength(50);

    builder
      .Entity<PermissionAssignment>()
      .Property(x => x.Effect)
      .HasConversion<string>()
      .HasMaxLength(20);

    builder
      .Entity<PermissionAssignment>()
      .Property(x => x.ScopeKind)
      .HasConversion<string>()
      .HasMaxLength(50);

    builder
      .Entity<PermissionAssignment>()
      .HasIndex(x => new { x.ScopeKind, x.ScopeId });

    builder
      .Entity<PermissionAssignment>()
      .HasIndex(x => new { x.PrincipalKind, x.PrincipalId });

    builder
      .Entity<PermissionAssignment>()
      .HasIndex(x => new
      {
        x.PrincipalKind,
        x.PrincipalId,
        x.PermissionName,
        x.ScopeKind,
        x.ScopeId,
        x.Effect
      })
      .IsUnique()
      .AreNullsDistinct(false);

    // Persistence invariants. ScopeKind is stored as its string name (HasConversion<string>()).
    // These constraints reject invalid scope/ownership combinations at the DB boundary, so a row
    // that bypasses the manager cannot be persisted in a state the evaluator would misauthorize.
    // ScopeKind: 'Server' = server scope (null ScopeId/OwningTenantId); 'Tenant' = tenant; the
    // remainder are resource scopes (Device/DeviceGroup/CustomerTenant/UserGroup) which require
    // a concrete ScopeId. 'Unknown' (sentinel, never persisted) is excluded from these checks.
    builder
      .Entity<PermissionAssignment>()
      .HasCheckConstraint(
        "CA_PermissionAssignments_Server_NullScope",
        "\"ScopeKind\" <> 'Server' OR (\"ScopeId\" IS NULL AND \"OwningTenantId\" IS NULL)");

    builder
      .Entity<PermissionAssignment>()
      .HasCheckConstraint(
        "CA_PermissionAssignments_NonServer_OwningTenant",
        "\"ScopeKind\" IN ('Unknown', 'Server') OR \"OwningTenantId\" IS NOT NULL");

    builder
      .Entity<PermissionAssignment>()
      .HasCheckConstraint(
        "CA_PermissionAssignments_ScopeKind_ScopeId",
        "\"ScopeKind\" NOT IN ('Tenant', 'Device', 'DeviceGroup', 'CustomerTenant', 'UserGroup') OR \"ScopeId\" IS NOT NULL");
  }

  private static void ConfigureServerAlert(ModelBuilder builder)
  {
    builder
      .Entity<ServerAlert>()
      .HasKey(x => x.Id);
  }

  private static List<int>? DeserializeDesktopSessionIds(string? value) =>
    string.IsNullOrWhiteSpace(value)
      ? null
      : JsonSerializer.Deserialize<List<int>>(value) ?? [];

  private static void SeedDatabase(ModelBuilder builder)
  {
    builder
        .Entity<ServerAlert>()
        .HasData(new ServerAlert
        {
          Id = Guid.Parse("00000000-0000-0000-0000-000000000001"),
          Message = string.Empty,
          Severity = MessageSeverity.Information,
          IsDismissable = true,
          IsSticky = false,
          IsEnabled = false
        });
  }

  private static string? SerializeDesktopSessionIds(IReadOnlyList<int>? values) =>
    values is null ? null : JsonSerializer.Serialize(values);

  private void ConfigureAgentInstallerKeys(ModelBuilder builder)
  {
    // Stored by name with a wide cap, so the table reads without the code and a longer member
    // name added later cannot fail a revoke at write time.
    builder
      .Entity<AgentInstallerKey>()
      .Property(x => x.RevokedReason)
      .HasConversion<string>()
      .HasMaxLength(64);

    // Usage rows are audit history, so deleting the key nulls the link instead of taking the rows
    // with it. The rows are still purged by age once they pass the history window.
    builder
      .Entity<AgentInstallerKey>()
      .HasMany(x => x.Usages)
      .WithOne(x => x.AgentInstallerKey)
      .HasForeignKey(x => x.AgentInstallerKeyId)
      .OnDelete(DeleteBehavior.SetNull);

    // NoAction instead of Restrict, so deleting a tenant cascades to devices and keys in one
    // statement without a per-row check aborting it on deletion order.
    builder
      .Entity<Device>()
      .HasOne<AgentInstallerKey>()
      .WithMany()
      .HasForeignKey(x => x.AgentInstallerKeyId)
      .OnDelete(DeleteBehavior.NoAction);

    if (_tenantId is not null)
    {
      builder
        .Entity<AgentInstallerKey>()
        .HasQueryFilter(x => x.TenantId == _tenantId);
    }
  }

  private void ConfigureAgentInstallerKeyUsages(ModelBuilder builder)
  {
    builder
      .Entity<AgentInstallerKeyUsage>()
      .HasKey(x => x.Id);

    if (_tenantId is not null)
    {
      builder
        .Entity<AgentInstallerKeyUsage>()
        .HasQueryFilter(x => x.TenantId == _tenantId);
    }
  }

  private void ConfigureCustomers(ModelBuilder builder)
  {
    builder
      .Entity<Customer>()
      .HasIndex(x => new { x.TenantId, x.Name })
      .IsUnique();

    builder
      .Entity<Device>()
      .HasOne(x => x.Customer)
      .WithMany()
      .HasForeignKey(x => x.CustomerId)
      .OnDelete(DeleteBehavior.SetNull);

    if (_tenantId is not null)
    {
      builder
        .Entity<Customer>()
        .HasQueryFilter(x => x.TenantId == _tenantId);
    }
  }

  private void ConfigureDeviceGroups(ModelBuilder builder)
  {
    builder
      .Entity<DeviceGroup>()
      .HasIndex(x => new { x.TenantId, x.Name })
      .IsUnique();

    builder
      .Entity<DeviceGroupMember>()
      .HasIndex(x => new { x.DeviceGroupId, x.DeviceId })
      .IsUnique();

    builder
      .Entity<DeviceGroupMember>()
      .HasOne(x => x.DeviceGroup)
      .WithMany(x => x.Members)
      .HasForeignKey(x => x.DeviceGroupId)
      .OnDelete(DeleteBehavior.Cascade);

    builder
      .Entity<DeviceGroupMember>()
      .HasOne(x => x.Device)
      .WithMany(x => x.DeviceGroupMembers)
      .HasForeignKey(x => x.DeviceId)
      .OnDelete(DeleteBehavior.Cascade);

    if (_tenantId is not null)
    {
      builder
        .Entity<DeviceGroup>()
        .HasQueryFilter(x => x.TenantId == _tenantId);

      builder
        .Entity<DeviceGroupMember>()
        .HasQueryFilter(x => x.Device != null && x.Device.TenantId == _tenantId);
    }
  }

  private void ConfigureDevices(ModelBuilder builder)
  {
    builder
      .Entity<Device>()
      .OwnsMany(x => x.Drives)
      .ToJson();

    if (_tenantId is not null)
    {
      builder
        .Entity<Device>()
        .HasQueryFilter(x => x.TenantId == _tenantId);
    }
  }

  private void ConfigureLogonTokens(ModelBuilder builder)
  {
    builder
      .Entity<LogonToken>()
      .Property(x => x.SessionExpirationMinutes)
      .HasDefaultValue(DtoLimits.SessionExpirationMinutesDefault);

    builder
      .Entity<LogonToken>()
      .Property(x => x.AllowedDesktopSessionIds)
      .HasColumnType("jsonb")
      .HasConversion(new ValueConverter<IReadOnlyList<int>?, string?>(
        values => SerializeDesktopSessionIds(values),
        value => DeserializeDesktopSessionIds(value)))
      .Metadata.SetValueComparer(new ValueComparer<IReadOnlyList<int>?>(
        (left, right) => left == null
          ? right == null
          : right != null && left.SequenceEqual(right),
        values => values == null ? 0 : values.Aggregate(0, HashCode.Combine),
        values => values == null ? null : values.ToArray()));

    builder
      .Entity<LogonToken>()
      .HasIndex(x => x.Token)
      .IsUnique();

    builder
      .Entity<LogonToken>()
      .HasOne(x => x.Device)
      .WithMany(x => x.LogonTokens)
      .HasForeignKey(x => x.DeviceId)
      .OnDelete(DeleteBehavior.Cascade);

    builder
      .Entity<LogonToken>()
      .HasOne(x => x.User)
      .WithMany(x => x.LogonTokens)
      .HasForeignKey(x => x.UserId)
      .OnDelete(DeleteBehavior.Cascade);

    if (_tenantId is not null)
    {
      builder
        .Entity<LogonToken>()
        .HasQueryFilter(x => x.TenantId == _tenantId);
    }
  }

  private void ConfigurePersonalAccessTokens(ModelBuilder builder)
  {
    builder
      .Entity<PersonalAccessToken>()
      .Property(x => x.PermissionMode)
      .HasConversion<string>()
      .HasMaxLength(50)
      .HasDefaultValue(PersonalAccessTokenPermissionMode.Restricted)
      .HasSentinel(PersonalAccessTokenPermissionMode.Restricted);

    builder
      .Entity<PersonalAccessToken>()
      .HasIndex(x => x.HashedKey)
      .IsUnique();

    builder
      .Entity<PersonalAccessToken>()
      .Property(x => x.HashedKey)
      .IsRequired();

    builder
      .Entity<PersonalAccessToken>()
      .HasOne(x => x.User)
      .WithMany(x => x.PersonalAccessTokens)
      .HasForeignKey(x => x.UserId)
      .OnDelete(DeleteBehavior.Cascade);

    if (_userId is not null)
    {
      builder
        .Entity<PersonalAccessToken>()
        .HasQueryFilter(x => x.UserId == _userId);
    }
    else if (_tenantId is not null)
    {
      builder
        .Entity<PersonalAccessToken>()
        .HasQueryFilter(x => x.User != null && x.User.TenantId == _tenantId);
    }
  }

  private void ConfigureScripts(ModelBuilder builder)
  {
    // OwnerUserId is part of the key so two users can each hold a personal folder with the same
    // name under the same parent. Nulls stay not-distinct so tenant rows (null owner) keep the
    // original one-name-per-parent behavior.
    builder
      .Entity<ScriptFolder>()
      .HasIndex(x => new { x.TenantId, x.ParentId, x.Name, x.OwnerUserId })
      .IsUnique()
      .AreNullsDistinct(false);

    // NO ACTION checks the rule at the end of the statement instead of per row. Deleting a tenant
    // cascades to its folders, scripts, and schedules in one statement, and the deferred check lets
    // that finish without the folder self-reference or a script's folder link aborting it partway.
    builder
      .Entity<ScriptFolder>()
      .HasOne(x => x.Parent)
      .WithMany(x => x.Children)
      .HasForeignKey(x => x.ParentId)
      .OnDelete(DeleteBehavior.NoAction);

    builder
      .Entity<ScriptFolder>()
      .HasMany(x => x.Scripts)
      .WithOne(x => x.Folder)
      .HasForeignKey(x => x.FolderId)
      .OnDelete(DeleteBehavior.NoAction);

    builder
      .Entity<ScriptDefinition>()
      .HasIndex(x => new { x.TenantId, x.FolderId, x.Name, x.OwnerUserId })
      .IsUnique()
      .AreNullsDistinct(false);

    // Deleting a user deletes their personal library. SetNull would promote personal scripts and
    // folders into the shared tenant library instead.
    builder
      .Entity<ScriptDefinition>()
      .HasOne(x => x.OwnerUser)
      .WithMany()
      .HasForeignKey(x => x.OwnerUserId)
      .OnDelete(DeleteBehavior.Cascade);

    builder
      .Entity<ScriptFolder>()
      .HasOne(x => x.OwnerUser)
      .WithMany()
      .HasForeignKey(x => x.OwnerUserId)
      .OnDelete(DeleteBehavior.Cascade);

    // A schedule cannot outlive its script. A user delete cascades to their personal scripts, and
    // a schedule bound to one goes with it. An explicit script delete also takes its schedules,
    // guarded by the schedule delete permission. Targets and runs are worthless
    // without their schedule, so those follow it.
    builder
      .Entity<ScriptSchedule>()
      .HasOne(x => x.Script)
      .WithMany()
      .HasForeignKey(x => x.ScriptId)
      .OnDelete(DeleteBehavior.Cascade);

    builder
      .Entity<ScriptSchedule>()
      .HasMany(x => x.Targets)
      .WithOne(x => x.Schedule)
      .HasForeignKey(x => x.ScheduleId)
      .OnDelete(DeleteBehavior.Cascade);

    builder
      .Entity<ScriptSchedule>()
      .HasMany(x => x.Runs)
      .WithOne(x => x.Schedule)
      .HasForeignKey(x => x.ScheduleId)
      .OnDelete(DeleteBehavior.Cascade);

    // A target that names a device, group, tag, or customer nobody has anymore means nothing, so the row
    // goes with the principal. Left to convention these would be NO ACTION, which makes a tag that any
    // schedule targets impossible to delete.
    // The anchor is a wall clock, and Npgsql's default timestamptz rejects the Unspecified kind.
    builder
      .Entity<ScriptSchedule>()
      .Property(x => x.StartAt)
      .HasColumnType("timestamp without time zone");

    builder
      .Entity<ScriptScheduleTarget>()
      .HasOne(x => x.Device)
      .WithMany()
      .HasForeignKey(x => x.DeviceId)
      .OnDelete(DeleteBehavior.Cascade);

    builder
      .Entity<ScriptScheduleTarget>()
      .HasOne(x => x.DeviceGroup)
      .WithMany()
      .HasForeignKey(x => x.DeviceGroupId)
      .OnDelete(DeleteBehavior.Cascade);

    builder
      .Entity<ScriptScheduleTarget>()
      .HasOne(x => x.Tag)
      .WithMany()
      .HasForeignKey(x => x.TagId)
      .OnDelete(DeleteBehavior.Cascade);

    builder
      .Entity<ScriptScheduleTarget>()
      .HasOne(x => x.Customer)
      .WithMany()
      .HasForeignKey(x => x.CustomerId)
      .OnDelete(DeleteBehavior.Cascade);

    // A CHECK cannot look at another table, so this pins the shape only and the foreign keys prove
    // the id exists.
    builder
      .Entity<ScriptScheduleTarget>()
      .ToTable(t =>
      {
        t.HasCheckConstraint(
          "CK_ScriptScheduleTargets_Kind_Target",
          $"(\"{nameof(ScriptScheduleTarget.Kind)}\" = {(int)ScriptScheduleTargetKind.Device} AND \"{nameof(ScriptScheduleTarget.DeviceId)}\" IS NOT NULL AND \"{nameof(ScriptScheduleTarget.DeviceGroupId)}\" IS NULL AND \"{nameof(ScriptScheduleTarget.TagId)}\" IS NULL AND \"{nameof(ScriptScheduleTarget.CustomerId)}\" IS NULL) OR " +
          $"(\"{nameof(ScriptScheduleTarget.Kind)}\" = {(int)ScriptScheduleTargetKind.DeviceGroup} AND \"{nameof(ScriptScheduleTarget.DeviceId)}\" IS NULL AND \"{nameof(ScriptScheduleTarget.DeviceGroupId)}\" IS NOT NULL AND \"{nameof(ScriptScheduleTarget.TagId)}\" IS NULL AND \"{nameof(ScriptScheduleTarget.CustomerId)}\" IS NULL) OR " +
          $"(\"{nameof(ScriptScheduleTarget.Kind)}\" = {(int)ScriptScheduleTargetKind.Tag} AND \"{nameof(ScriptScheduleTarget.DeviceId)}\" IS NULL AND \"{nameof(ScriptScheduleTarget.DeviceGroupId)}\" IS NULL AND \"{nameof(ScriptScheduleTarget.TagId)}\" IS NOT NULL AND \"{nameof(ScriptScheduleTarget.CustomerId)}\" IS NULL) OR " +
          $"(\"{nameof(ScriptScheduleTarget.Kind)}\" = {(int)ScriptScheduleTargetKind.Customer} AND \"{nameof(ScriptScheduleTarget.DeviceId)}\" IS NULL AND \"{nameof(ScriptScheduleTarget.DeviceGroupId)}\" IS NULL AND \"{nameof(ScriptScheduleTarget.TagId)}\" IS NULL AND \"{nameof(ScriptScheduleTarget.CustomerId)}\" IS NOT NULL)");
      });

    builder
      .Entity<ScriptSchedule>()
      .HasIndex(x => new { x.TenantId, x.Name })
      .IsUnique();

    // The due scan asks for enabled schedules whose window has arrived. Without this the scan reads
    // every schedule row in the tenant on every tick of every instance.
    builder
      .Entity<ScriptSchedule>()
      .HasIndex(x => new { x.IsEnabled, x.NextRunAt });

    builder
      .Entity<ScriptScheduleTarget>()
      .HasIndex(x => new { x.ScheduleId, x.Kind });

    builder
      .Entity<ScriptRun>()
      .HasIndex(x => new { x.ScheduleId, x.StartedAt });

    // A run pins the script it fired for, and SetNull lets the history outlive the deleted definition.
    builder
      .Entity<ScriptRun>()
      .HasOne(x => x.Script)
      .WithMany()
      .HasForeignKey(x => x.ScriptId)
      .OnDelete(DeleteBehavior.SetNull);

    builder
      .Entity<ScriptRunResult>()
      .HasOne(x => x.Run)
      .WithMany(x => x.Results)
      .HasForeignKey(x => x.RunId)
      .OnDelete(DeleteBehavior.Cascade);

    // A result row is history, so unenrolling the device it describes has to leave it standing. The
    // name was copied onto the row when it was written, so the row stays readable without the device.
    builder
      .Entity<ScriptRunResult>()
      .HasOne(x => x.Device)
      .WithMany()
      .HasForeignKey(x => x.DeviceId)
      .OnDelete(DeleteBehavior.SetNull);

    // A result can be uploaded more than once, so it has to land on the row it belongs to rather than
    // adding a second one for the same device.
    builder
      .Entity<ScriptRunResult>()
      .HasIndex(x => new { x.RunId, x.DeviceId })
      .IsUnique();

    // Only rows still waiting on a result are indexed. The sweep and the pull both ask about those, and the
    // set stays small however much history the table accumulates, so neither reads the finished rows. The
    // values come from the enum so the filter cannot drift from it.
    builder
      .Entity<ScriptRunResult>()
      .HasIndex(x => new { x.Status, x.Deadline })
      .HasFilter($"\"Status\" IN ({(int)ScriptRunResultStatus.Created}, {(int)ScriptRunResultStatus.Dispatched})");

    if (_tenantId is not null)
    {
      builder
        .Entity<ScriptFolder>()
        .HasQueryFilter(x => x.TenantId == _tenantId);

      builder
        .Entity<ScriptDefinition>()
        .HasQueryFilter(x => x.TenantId == _tenantId);

      builder
        .Entity<ScriptSchedule>()
        .HasQueryFilter(x => x.TenantId == _tenantId);

      builder
        .Entity<ScriptScheduleTarget>()
        .HasQueryFilter(x => x.TenantId == _tenantId);

      builder
        .Entity<ScriptRun>()
        .HasQueryFilter(x => x.TenantId == _tenantId);

      builder
        .Entity<ScriptRunResult>()
        .HasQueryFilter(x => x.TenantId == _tenantId);
    }
  }

  private void ConfigureServiceAccounts(ModelBuilder builder)
  {
    // Service accounts intentionally have NO tenant or user query filter. Authorization
    // evaluation and admin services must never accidentally hide relevant rows, and
    // server-scoped accounts do not map to the tenant filter model. Tenant-facing CRUD
    // applies tenant predicates explicitly in service code.

    builder
      .Entity<ServiceAccount>()
      .Property(x => x.Kind)
      .HasConversion<string>()
      .HasMaxLength(50);

    builder
      .Entity<ServiceAccount>()
      .Property(x => x.AccessMode)
      .HasConversion<string>()
      .HasMaxLength(50)
      .HasDefaultValue(ServiceAccountAccessMode.Restricted)
      .HasSentinel(ServiceAccountAccessMode.Restricted);

    builder
      .Entity<ServiceAccount>()
      .ToTable(t =>
      {
        t.HasCheckConstraint(
          "CK_ServiceAccounts_Kind_TenantId",
          $"(\"{nameof(ServiceAccount.Kind)}\" = '{nameof(ServiceAccountKind.Server)}' AND \"{nameof(ServiceAccount.TenantId)}\" IS NULL) OR " +
          $"(\"{nameof(ServiceAccount.Kind)}\" = '{nameof(ServiceAccountKind.Tenant)}' AND \"{nameof(ServiceAccount.TenantId)}\" IS NOT NULL)");
      });

    builder
      .Entity<ServiceAccount>()
      .HasIndex(x => x.Name)
      .HasDatabaseName("IX_ServiceAccounts_Server_Name")
      .IsUnique()
      .HasFilter(_serverKindFilter);

    builder
      .Entity<ServiceAccount>()
      .HasIndex(x => new { x.TenantId, x.Name })
      .HasDatabaseName("IX_ServiceAccounts_TenantId_Name")
      .IsUnique()
      .HasFilter(_tenantKindFilter);

    builder
      .Entity<ServiceAccount>()
      .HasOne(x => x.Tenant)
      .WithMany()
      .HasForeignKey(x => x.TenantId)
      .OnDelete(DeleteBehavior.Cascade);

    builder
      .Entity<ServiceAccount>()
      .HasMany(x => x.Credentials)
      .WithOne(x => x.ServiceAccount)
      .HasForeignKey(x => x.ServiceAccountId)
      .OnDelete(DeleteBehavior.Cascade);
  }

  private void ConfigureTags(ModelBuilder builder)
  {
    builder
      .Entity<Tag>()
      .HasIndex(x => new { x.Name, x.TenantId })
      .IsUnique();

    if (_tenantId is not null)
    {
      builder
        .Entity<Tag>()
        .HasQueryFilter(x => x.TenantId == _tenantId);
    }
  }

  private void ConfigureTenant(ModelBuilder builder)
  {
    builder.Entity<Tenant>()
      .HasMany(t => t.Devices)
      .WithOne(d => d.Tenant)
      .HasForeignKey(d => d.TenantId)
      .OnDelete(DeleteBehavior.Cascade);

    builder.Entity<Tenant>()
      .HasMany(t => t.Tags)
      .WithOne(tag => tag.Tenant)
      .HasForeignKey(tag => tag.TenantId)
      .OnDelete(DeleteBehavior.Cascade);

    builder.Entity<Tenant>()
      .HasMany(t => t.TenantSettings)
      .WithOne(setting => setting.Tenant)
      .HasForeignKey(setting => setting.TenantId)
      .OnDelete(DeleteBehavior.Cascade);

    builder.Entity<Tenant>()
      .HasMany(t => t.Users)
      .WithOne(u => u.Tenant)
      .HasForeignKey(u => u.TenantId)
      .OnDelete(DeleteBehavior.Cascade);

    builder.Entity<Tenant>()
      .HasMany(t => t.TenantInvites)
      .WithOne(invite => invite.Tenant)
      .HasForeignKey(invite => invite.TenantId)
      .OnDelete(DeleteBehavior.Cascade);

    builder.Entity<Tenant>()
      .HasMany(t => t.Customers)
      .WithOne(c => c.Tenant)
      .HasForeignKey(c => c.TenantId)
      .OnDelete(DeleteBehavior.Cascade);

    builder.Entity<Tenant>()
      .HasMany(t => t.DeviceGroups)
      .WithOne(dg => dg.Tenant)
      .HasForeignKey(dg => dg.TenantId)
      .OnDelete(DeleteBehavior.Cascade);

    builder.Entity<Tenant>()
      .HasMany(t => t.UserGroups)
      .WithOne(ug => ug.Tenant)
      .HasForeignKey(ug => ug.TenantId)
      .OnDelete(DeleteBehavior.Cascade);

    builder.Entity<Tenant>()
      .HasMany(t => t.LogonTokens)
      .WithOne(lt => lt.Tenant)
      .HasForeignKey(lt => lt.TenantId)
      .OnDelete(DeleteBehavior.Cascade);
  }

  private void ConfigureTenantInvites(ModelBuilder builder)
  {
    builder
      .Entity<TenantInvite>()
      .HasIndex(x => x.ActivationCode);

    if (_tenantId is not null)
    {
      builder
        .Entity<TenantInvite>()
        .HasQueryFilter(x => x.TenantId == _tenantId);
    }
  }

  private void ConfigureTenantSettings(ModelBuilder builder)
  {
    builder
      .Entity<TenantSetting>()
      .HasIndex(x => new { x.Name, x.TenantId })
      .IsUnique();

    if (_tenantId is not null)
    {
      builder
        .Entity<TenantSetting>()
        .HasQueryFilter(x => x.TenantId == _tenantId);
    }
  }

  private void ConfigureUserGroups(ModelBuilder builder)
  {
    builder
      .Entity<UserGroup>()
      .HasIndex(x => new { x.TenantId, x.Name })
      .IsUnique();

    builder
      .Entity<UserGroupMember>()
      .HasIndex(x => new { x.UserGroupId, x.UserId })
      .IsUnique();

    builder
      .Entity<UserGroupMember>()
      .HasOne(x => x.UserGroup)
      .WithMany(x => x.Members)
      .HasForeignKey(x => x.UserGroupId)
      .OnDelete(DeleteBehavior.Cascade);

    builder
      .Entity<UserGroupMember>()
      .HasOne(x => x.User)
      .WithMany(x => x.UserGroupMembers)
      .HasForeignKey(x => x.UserId)
      .OnDelete(DeleteBehavior.Cascade);

    if (_tenantId is not null)
    {
      builder
        .Entity<UserGroup>()
        .HasQueryFilter(x => x.TenantId == _tenantId);

      builder
        .Entity<UserGroupMember>()
        .HasQueryFilter(x => x.User != null && x.User.TenantId == _tenantId);
    }
  }

  private void ConfigureUserPreferences(ModelBuilder builder)
  {
    builder
      .Entity<UserPreference>()
      .HasIndex(x => new { x.Name, x.UserId })
      .IsUnique();

    if (_userId is not null)
    {
      builder
        .Entity<UserPreference>()
        .HasQueryFilter(x => x.UserId == _userId);
    }
    else if (_tenantId is not null)
    {
      builder
        .Entity<UserPreference>()
        .HasQueryFilter(x => x.User != null && x.User.TenantId == _tenantId);
    }
  }

  private void ConfigureUsers(ModelBuilder builder)
  {
    builder
      .Entity<AppUser>()
      .Property(x => x.AccountType)
      .HasConversion<string>()
      .HasMaxLength(50);

    builder
      .Entity<AppUser>()
      .Property(x => x.CreatedAt)
      .HasDefaultValueSql("CURRENT_TIMESTAMP");

    builder
      .Entity<AppUser>()
      .HasMany(x => x.UserPreferences)
      .WithOne(x => x.User)
      .HasForeignKey(x => x.UserId)
      .OnDelete(DeleteBehavior.Cascade);

    if (_tenantId is not null)
    {
      builder
        .Entity<AppUser>()
        .HasQueryFilter(x => x.TenantId == _tenantId);
    }
  }

  private void ConfigureUserStorage(ModelBuilder builder)
  {
    builder
      .Entity<UserStorageItem>()
      .HasIndex(x => new { x.Key, x.UserId })
      .IsUnique();

    builder
      .Entity<UserStorageItem>()
      .Property(x => x.Value)
      .HasMaxLength(UserStorageItem.MaxValueLength);

    builder
      .Entity<UserStorageItem>()
      .HasOne(x => x.User)
      .WithMany(u => u.UserStorageItems)
      .HasForeignKey(x => x.UserId)
      .OnDelete(DeleteBehavior.Cascade);

    if (_userId is not null)
    {
      builder
        .Entity<UserStorageItem>()
        .HasQueryFilter(x => x.UserId == _userId);
    }
    else if (_tenantId is not null)
    {
      builder
        .Entity<UserStorageItem>()
        .HasQueryFilter(x => x.User != null && x.User.TenantId == _tenantId);
    }
  }
}