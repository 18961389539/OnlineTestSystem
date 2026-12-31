using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Wpf.Services;
using Serilog;

namespace OnlineTestSystem.Wpf.ViewModels;

/// <summary>用户列表的一行（界面只读，不直接绑实体）。</summary>
public sealed class UserRowItem
{
    public int Id { get; init; }
    public string UserName { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public UserRole Role { get; init; }
    public bool IsActive { get; init; }
    public bool MustChangePassword { get; init; }
    public string RoleText { get; init; } = string.Empty;
    public string StatusText { get; init; } = string.Empty;
    public string LastLoginText { get; init; } = string.Empty;
    public bool IsActiveFlag => IsActive;
    public bool MustChangeFlag => MustChangePassword;
}

/// <summary>审计列表的一行。</summary>
public sealed class AuditRowItem
{
    public AuditEntry Entry { get; init; } = null!;
    public string TimeText { get; init; } = string.Empty;
    public string UserText { get; init; } = string.Empty;
    public string RoleText { get; init; } = string.Empty;
    public string ActionText { get; init; } = string.Empty;
    public string TargetText { get; init; } = string.Empty;
    public string SummaryText { get; init; } = string.Empty;
    public bool Success { get; init; }
    public string SuccessText { get; init; } = string.Empty;
}

/// <summary>审计详情的字段级前后值。</summary>
public sealed class AuditChangeItem
{
    public string Key { get; init; } = string.Empty;
    public string Before { get; init; } = string.Empty;
    public string After { get; init; } = string.Empty;
}

/// <summary>
/// 用户与审计页：账号增改、角色与停用、口令重置；审计查询（日期/用户/动作）、
/// 字段级前后值对比与 CSV 导出。写操作全部要求 ManageUsers 权限。
/// </summary>
public partial class UsersAuditViewModel : ObservableObject, IDisposable
{
    private readonly UserAccountService _accounts;
    private readonly AuditService _audit;
    private readonly SessionService _session;
    private readonly AuditLogger _logger;
    private readonly OnlineTestRepository? _repo;
    private readonly AuditIntegrityService? _integrity;

    public ObservableCollection<UserRowItem> Users { get; } = new();
    public ObservableCollection<AuditRowItem> Entries { get; } = new();
    public ObservableCollection<AuditChangeItem> SelectedChanges { get; } = new();
    public ObservableCollection<QualityOption<UserRole>> RoleOptions { get; } = new();
    public ObservableCollection<QualityOption<string>> ActionOptions { get; } = new();

    /// <summary>空状态可见性由集合内容驱动，避免空表只留一片白。</summary>
    public bool HasUsers => Users.Count > 0;
    public bool HasEntries => Entries.Count > 0;
    public bool HasSelectedUser => SelectedUser != null;
    public bool HasSelectedEntry => SelectedEntry != null;
    public bool HasSelectedChanges => SelectedChanges.Count > 0;
    public bool ShowNoChangeHint => HasSelectedEntry && !HasSelectedChanges;

    [ObservableProperty] private UserRowItem? _selectedUser;
    [ObservableProperty] private AuditRowItem? _selectedEntry;
    [ObservableProperty] private bool _isNewUserExpanded;

    // 新增账号表单
    [ObservableProperty] private string _newUserName = string.Empty;
    [ObservableProperty] private string _newDisplayName = string.Empty;
    [ObservableProperty] private QualityOption<UserRole>? _newRole;
    [ObservableProperty] private string _newPassword = string.Empty;
    [ObservableProperty] private string _userError = string.Empty;

    // 编辑选中账号
    [ObservableProperty] private string _editDisplayName = string.Empty;
    [ObservableProperty] private QualityOption<UserRole>? _editRole;
    [ObservableProperty] private bool _editIsActive = true;
    [ObservableProperty] private string _resetPassword = string.Empty;

    // 审计筛选
    [ObservableProperty] private DateTime _auditFrom = DateTime.Today.AddDays(-6);
    [ObservableProperty] private DateTime _auditTo = DateTime.Today;
    [ObservableProperty] private string _auditUserFilter = string.Empty;
    [ObservableProperty] private QualityOption<string>? _auditActionFilter;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAccountsTabVisible))]
    [NotifyPropertyChangedFor(nameof(HasAnyAdminAccess))]
    [NotifyPropertyChangedFor(nameof(ShowAccountsActions))]
    private bool _canManageUsers;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAuditTabVisible))]
    [NotifyPropertyChangedFor(nameof(HasAnyAdminAccess))]
    [NotifyPropertyChangedFor(nameof(ShowAuditActions))]
    private bool _canViewAudit;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowAccountsActions))]
    [NotifyPropertyChangedFor(nameof(ShowAuditActions))]
    private int _selectedTabIndex;

    public bool IsAccountsTabVisible => CanManageUsers;
    public bool IsAuditTabVisible => CanViewAudit;
    public bool HasAnyAdminAccess => CanManageUsers || CanViewAudit;
    public bool ShowAccountsActions => CanManageUsers && SelectedTabIndex == 0;
    public bool ShowAuditActions => CanViewAudit && SelectedTabIndex == 1;

    [ObservableProperty] private string _usersSummary = string.Empty;
    [ObservableProperty] private string _auditSummary = string.Empty;
    [ObservableProperty] private string _detailText = string.Empty;
    [ObservableProperty] private string _selectedEntryMetaText = string.Empty;
    [ObservableProperty] private string _selectedEntryNoteText = string.Empty;

    // 审计保留策略与外部锚定校验
    [ObservableProperty] private int _auditRetentionDays;
    [ObservableProperty] private string _auditIntegrityText = string.Empty;
    [ObservableProperty] private string _auditPolicyText = string.Empty;

    public UsersAuditViewModel(
        UserAccountService accounts,
        AuditService audit,
        SessionService session,
        AuditLogger logger,
        OnlineTestRepository? repo = null,
        AuditIntegrityService? integrity = null)
    {
        _accounts = accounts;
        _audit = audit;
        _session = session;
        _logger = logger;
        _repo = repo;
        _integrity = integrity;

        Users.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasUsers));
        Entries.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasEntries));
        SelectedChanges.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasSelectedChanges));
            OnPropertyChanged(nameof(ShowNoChangeHint));
        };

        RebuildRoleOptions();
        RebuildActionOptions();

        _session.Changed += OnSessionChanged;
        App.LanguageChanged += OnLanguageChanged;
        RefreshPermissions();
    }

    public async Task ActivateAsync()
    {
        RefreshPermissions();

        if (CanViewAudit) await LoadAuditPolicyAsync();
        if (CanManageUsers) await RefreshUsersAsync();
        if (CanViewAudit) await RefreshAuditAsync();
    }

    private async Task LoadAuditPolicyAsync()
    {
        if (_repo == null) return;
        try
        {
            AuditRetentionDays = (await _repo.GetRuntimeSettingsAsync()).AuditRetentionDays;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Load audit retention policy failed");
        }
    }

    private void OnSessionChanged() => RefreshPermissions();

    private void OnLanguageChanged(string language)
    {
        RebuildRoleOptions();
        RebuildActionOptions();
        _ = RefreshUsersAsync();
        _ = RefreshAuditAsync();
    }

    private void RefreshPermissions()
    {
        CanManageUsers = _session.Has(AppPermission.ManageUsers);
        CanViewAudit = _session.Has(AppPermission.ViewAudit);

        if (!CanManageUsers)
        {
            Users.Clear();
            SelectedUser = null;
        }

        if (!CanViewAudit)
        {
            Entries.Clear();
            SelectedEntry = null;
            SelectedChanges.Clear();
        }

        EnsureSelectedTab();
    }

    private bool _tabsInitialized;

    private void EnsureSelectedTab()
    {
        if (!_tabsInitialized)
        {
            SelectedTabIndex = IsAuditTabVisible && !IsAccountsTabVisible ? 1 : 0;
            _tabsInitialized = true;
            return;
        }

        if (SelectedTabIndex == 0 && !IsAccountsTabVisible)
            SelectedTabIndex = IsAuditTabVisible ? 1 : 0;
        else if (SelectedTabIndex == 1 && !IsAuditTabVisible)
            SelectedTabIndex = IsAccountsTabVisible ? 0 : 1;
    }

    private void RebuildRoleOptions()
    {
        var currentNew = NewRole?.Value ?? UserRole.Operator;
        var currentEdit = EditRole?.Value ?? UserRole.Operator;

        RoleOptions.Clear();
        RoleOptions.Add(new QualityOption<UserRole>(UserRole.Operator, Loc.T("RoleOperator", "Operator")));
        RoleOptions.Add(new QualityOption<UserRole>(UserRole.Inspector, Loc.T("RoleInspector", "Inspector")));
        RoleOptions.Add(new QualityOption<UserRole>(UserRole.Administrator, Loc.T("RoleAdministrator", "Administrator")));

        NewRole = RoleOptions.FirstOrDefault(x => x.Value == currentNew) ?? RoleOptions[0];
        EditRole = RoleOptions.FirstOrDefault(x => x.Value == currentEdit) ?? RoleOptions[0];
    }

    private void RebuildActionOptions()
    {
        var current = AuditActionFilter?.Value ?? string.Empty;

        ActionOptions.Clear();
        ActionOptions.Add(new QualityOption<string>(string.Empty, Loc.T("UaAllActions", "All actions")));
        foreach (var action in AuditActions.All)
            ActionOptions.Add(new QualityOption<string>(action, ActionLabel(action)));

        AuditActionFilter = ActionOptions.FirstOrDefault(x => x.Value == current) ?? ActionOptions[0];
    }

    // ── 用户 ───────────────────────────────────────────────────────────────

    [RelayCommand]
    private void ToggleNewUser()
    {
        IsNewUserExpanded = !IsNewUserExpanded;
        if (IsNewUserExpanded)
        {
            UserError = string.Empty;
            NewUserName = string.Empty;
            NewDisplayName = string.Empty;
            NewPassword = string.Empty;
        }
    }

    [RelayCommand]
    public async Task RefreshUsersAsync()
    {
        if (!_session.Has(AppPermission.ManageUsers))
        {
            Users.Clear();
            SelectedUser = null;
            return;
        }

        try
        {
            var list = await _accounts.ListUsersAsync();
            Users.Clear();
            foreach (var user in list)
            {
                Users.Add(new UserRowItem
                {
                    Id = user.Id,
                    UserName = user.UserName,
                    DisplayName = user.DisplayName,
                    Role = user.Role,
                    IsActive = user.IsActive,
                    MustChangePassword = user.MustChangePassword,
                    RoleText = RoleLabel(user.Role),
                    StatusText = user.IsActive
                        ? Loc.T("UaActive", "Active")
                        : Loc.T("UaDisabled", "Disabled"),
                    LastLoginText = user.LastLoginAt is { } at
                        ? at.ToString("yyyy-MM-dd HH:mm")
                        : Loc.T("UaNeverLoggedIn", "Never")
                });
            }

            UsersSummary = Loc.F("UaUserCount", "{0} account(s)", Users.Count);
            UserError = string.Empty;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Load users failed");
            UserError = Loc.F("UaLoadUsersFailed", "Failed to load accounts: {0}", ex.Message);
        }
    }

    [RelayCommand]
    private void ShowNewUserForm()
    {
        IsNewUserExpanded = true;
    }

    partial void OnSelectedUserChanged(UserRowItem? value)
    {
        OnPropertyChanged(nameof(HasSelectedUser));
        if (value == null) return;

        EditDisplayName = value.DisplayName;
        EditRole = RoleOptions.FirstOrDefault(x => x.Value == value.Role) ?? RoleOptions[0];
        EditIsActive = value.IsActive;
        ResetPassword = string.Empty;
    }

    [RelayCommand]
    private async Task CreateUserAsync()
    {
        if (!RequireManageUsers()) return;

        (bool ok, string errorKey) result;
        try
        {
            result = await _accounts.CreateUserAsync(
                _session.UserName,
                NewUserName,
                NewDisplayName,
                NewRole?.Value ?? UserRole.Operator,
                NewPassword,
                _session.RoleName);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Create user failed");
            UserError = Loc.T("UaOperationFailed", "The operation failed.");
            return;
        }

        var (ok, errorKey) = result;
        if (!ok)
        {
            UserError = Describe(errorKey);
            return;
        }

        UiNotifier.Success(Loc.F("UaUserCreated", "Account created: {0}", NewUserName.Trim()));
        NewUserName = string.Empty;
        NewDisplayName = string.Empty;
        NewPassword = string.Empty;
        IsNewUserExpanded = false;
        UserError = string.Empty;
        await RefreshUsersAsync();
    }

    [RelayCommand]
    private async Task SaveUserAsync()
    {
        if (SelectedUser == null || !RequireManageUsers()) return;

        (bool ok, string errorKey) result;
        try
        {
            result = await _accounts.UpdateUserAsync(
                _session.UserName,
                SelectedUser.Id,
                EditDisplayName,
                EditRole?.Value ?? UserRole.Operator,
                isActive: EditIsActive,
                actorRole: _session.RoleName);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Update user failed");
            UserError = Loc.T("UaOperationFailed", "The operation failed.");
            return;
        }

        var (ok, errorKey) = result;
        if (!ok)
        {
            UserError = Describe(errorKey);
            return;
        }

        UiNotifier.Success(Loc.F("UaUserSaved", "Account updated: {0}", SelectedUser.UserName));
        UserError = string.Empty;
        await RefreshUsersAsync();
    }

    [RelayCommand]
    private async Task ResetUserPasswordAsync()
    {
        if (SelectedUser == null || !RequireManageUsers()) return;

        (bool ok, string errorKey) result;
        try
        {
            result = await _accounts.ResetPasswordAsync(
                _session.UserName, SelectedUser.Id, ResetPassword, _session.RoleName);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Reset user password failed");
            UserError = Loc.T("UaOperationFailed", "The operation failed.");
            return;
        }

        var (ok, errorKey) = result;
        if (!ok)
        {
            UserError = Describe(errorKey);
            return;
        }

        UiNotifier.Success(Loc.F("UaPasswordReset", "Password reset for {0}. The user must change it at next sign-in.",
            SelectedUser.UserName));
        ResetPassword = string.Empty;
        UserError = string.Empty;
        await RefreshUsersAsync();
    }

    [RelayCommand]
    private async Task DeleteUserAsync()
    {
        if (SelectedUser == null || !RequireManageUsers()) return;

        var confirm = UiNotifier.ShowDialog(
            null,
            Loc.F("UaDeleteConfirm", "Delete account '{0}'? This cannot be undone.", SelectedUser.UserName),
            Loc.T("TitleConfirm", "Confirm"),
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No);
        if (confirm != MessageBoxResult.Yes) return;

        (bool ok, string errorKey) result;
        try
        {
            result = await _accounts.DeleteUserAsync(
                _session.UserName, SelectedUser.Id, _session.RoleName);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Delete user failed");
            UserError = Loc.T("UaOperationFailed", "The operation failed.");
            return;
        }

        var (ok, errorKey) = result;
        if (!ok)
        {
            UserError = Describe(errorKey);
            return;
        }

        UiNotifier.Success(Loc.F("UaUserDeleted", "Account deleted: {0}", SelectedUser.UserName));
        SelectedUser = null;
        await RefreshUsersAsync();
    }

    private bool RequireManageUsers()
    {
        if (_session.Has(AppPermission.ManageUsers)) return true;
        UserError = Loc.T("AuthPermissionDenied", "The signed-in account is not allowed to do this.");
        return false;
    }

    /// <summary>审计动作编码保持稳定英文入库，界面按当前语言显示。</summary>
    private static string ActionLabel(string action) => Loc.T("AuditAction" + action, action);

    private static string RoleLabel(UserRole role) => role switch
    {
        UserRole.Administrator => Loc.T("RoleAdministrator", "Administrator"),
        UserRole.Inspector => Loc.T("RoleInspector", "Inspector"),
        _ => Loc.T("RoleOperator", "Operator")
    };

    /// <summary>审计记录里存的是角色英文名，按当前语言显示，未知值原样保留。</summary>
    private static string RoleLabel(string? role)
        => string.IsNullOrWhiteSpace(role)
            ? "—"
            : Enum.TryParse<UserRole>(role, ignoreCase: true, out var parsed) ? RoleLabel(parsed) : role;

    /// <summary>审计对象编码按当前语言显示；型号名、文件名等业务值原样保留。</summary>
    private static string TargetLabel(string? target) => target switch
    {
        null or "" => "—",
        "session" => Loc.T("UaTargetSession", "Session"),
        "devices" => Loc.T("UaTargetDevices", "Devices"),
        "device_event" => Loc.T("UaTargetDeviceEvent", "Device events"),
        "runtime_settings" => Loc.T("UaTargetRuntimeSettings", "Runtime settings"),
        "shift_statistics" => Loc.T("UaTargetShiftStatistics", "Shift statistics"),
        "audit_entry" => Loc.T("UaTargetAuditEntry", "Audit records"),
        "Io" => Loc.T("DevIo", "IO board (4I4D)"),
        "Pressure" => Loc.T("DevPressure", "Vacuum gauge (218A)"),
        "Electric" => Loc.T("DevElectric", "Power meter (ZWD415)"),
        "TempHumi" => Loc.T("DevTempHumi", "Temp/Humidity (BDSWL)"),
        "PowerSupply" => Loc.T("DevPowerSupply", "DC power supply (PSU)"),
        "AcPowerSource" => Loc.T("DevAcPowerSource", "AC power source (PA63000)"),
        _ => target
    };

    private static string Describe(string errorKey) => errorKey switch
    {
        "AuthErrUserName" => Loc.T("AuthErrUserName", "Enter a user name."),
        "AuthErrUserExists" => Loc.T("AuthErrUserExists", "This user name already exists."),
        "AuthErrUserNotFound" => Loc.T("AuthErrUserNotFound", "The account no longer exists."),
        "AuthErrLastAdmin" => Loc.T("AuthErrLastAdmin", "At least one active administrator must remain."),
        "AuthErrPwdShort" => Loc.F("AuthErrPwdShort", "The password must have at least {0} characters.",
            UserAccountService.MinPasswordLength),
        "AuthErrPwdWeak" => Loc.T("AuthErrPwdWeak", "This password is too easy to guess."),
        _ => Loc.T("UaOperationFailed", "The operation failed.")
    };

    // ── 审计 ───────────────────────────────────────────────────────────────

    [RelayCommand]
    public async Task RefreshAuditAsync()
    {
        if (!_session.Has(AppPermission.ViewAudit))
        {
            SelectedEntry = null;
            Entries.Clear();
            SelectedChanges.Clear();
            AuditSummary = Loc.T("UaAuditNoPermission", "The signed-in account cannot view the audit log.");
            return;
        }

        try
        {
            var query = new AuditQuery(
                From: AuditFrom,
                To: AuditTo,
                UserName: string.IsNullOrWhiteSpace(AuditUserFilter) ? null : AuditUserFilter.Trim(),
                Action: string.IsNullOrWhiteSpace(AuditActionFilter?.Value) ? null : AuditActionFilter!.Value,
                MaxRows: 500);

            var list = await _audit.QueryAsync(query);

            Entries.Clear();
            foreach (var entry in list)
            {
                var changes = AuditDiff.Compare(entry.BeforeJson, entry.AfterJson);
                Entries.Add(new AuditRowItem
                {
                    Entry = entry,
                    TimeText = entry.Timestamp.ToString("yyyy-MM-dd HH:mm:ss"),
                    UserText = entry.UserName,
                    RoleText = RoleLabel(entry.Role),
                    ActionText = ActionLabel(entry.Action),
                    TargetText = TargetLabel(entry.Target),
                    Success = entry.Success,
                    SuccessText = entry.Success ? Loc.T("UaOk", "OK") : Loc.T("UaFailed", "Failed"),
                    SummaryText = changes.Count > 0
                        ? Loc.F("UaChangedFields", "{0} field(s) changed", changes.Count)
                        : AuditDetailText.Translate(entry.Detail)
                });
            }

            AuditSummary = Loc.F("UaEntryCount", "{0} record(s)", Entries.Count);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Query audit log failed");
            AuditSummary = Loc.F("UaAuditFailed", "Audit query failed: {0}", ex.Message);
        }
    }

    partial void OnSelectedEntryChanged(AuditRowItem? value)
    {
        SelectedChanges.Clear();
        DetailText = string.Empty;
        SelectedEntryMetaText = string.Empty;
        SelectedEntryNoteText = string.Empty;
        OnPropertyChanged(nameof(HasSelectedEntry));
        OnPropertyChanged(nameof(ShowNoChangeHint));
        if (value == null) return;

        var entry = value.Entry;
        var changes = AuditDiff.Compare(entry.BeforeJson, entry.AfterJson);
        foreach (var change in changes)
        {
            SelectedChanges.Add(new AuditChangeItem
            {
                Key = AuditDetailText.FieldLabel(change.Key),
                Before = AuditDetailText.FieldValue(change.Key, change.Before),
                After = AuditDetailText.FieldValue(change.Key, change.After)
            });
        }

        string target = TargetLabel(entry.Target);
        SelectedEntryMetaText = Loc.F("UaDetailMeta", "{0} · {1} ({2}) · {3} → {4}",
            entry.Timestamp.ToString("yyyy-MM-dd HH:mm:ss"), entry.UserName,
            RoleLabel(entry.Role), ActionLabel(entry.Action), target);
        SelectedEntryNoteText = AuditDetailText.Translate(entry.Detail);
        DetailText = string.Join(Environment.NewLine, new[]
        {
            Loc.F("UaDetailTime", "Time: {0}", entry.Timestamp.ToString("yyyy-MM-dd HH:mm:ss")),
            Loc.F("UaDetailUser", "User: {0} ({1})", entry.UserName, RoleLabel(entry.Role)),
            Loc.F("UaDetailAction", "Action: {0}", ActionLabel(entry.Action)),
            Loc.F("UaDetailTarget", "Target: {0}", target),
            string.IsNullOrWhiteSpace(entry.Detail)
                ? string.Empty
                : Loc.F("UaDetailNote", "Note: {0}", AuditDetailText.Translate(entry.Detail))
        }.Where(x => x.Length > 0));
    }

    [RelayCommand]
    private void ExportAuditCsv()
    {
        if (Entries.Count == 0)
        {
            UiNotifier.Info(Loc.T("UaExportEmpty", "There is nothing to export."));
            return;
        }

        try
        {
            string dir = Path.Combine(
                string.IsNullOrWhiteSpace(App.ExportDirectory)
                    ? Path.Combine(AppContext.BaseDirectory, "Exports")
                    : App.ExportDirectory,
                "Audit");
            Directory.CreateDirectory(dir);

            string path = Path.Combine(dir, $"Audit_{DateTime.Now:yyyyMMdd_HHmmss}.csv");
            var labels = new AuditService.AuditCsvLabels(
                Loc.T("CsvAuditTimestamp", "Timestamp"),
                Loc.T("CsvAuditUser", "User"),
                Loc.T("CsvAuditRole", "Role"),
                Loc.T("CsvAuditAction", "Action"),
                Loc.T("CsvAuditTarget", "Target"),
                Loc.T("CsvAuditSuccess", "Success"),
                Loc.T("CsvAuditChangedFields", "ChangedFields"),
                Loc.T("CsvAuditDetail", "Detail"),
                Loc.T("CsvYes", "yes"),
                Loc.T("CsvNo", "no"));

            File.WriteAllText(
                path,
                AuditService.BuildCsv(
                    Entries.Select(x => x.Entry),
                    labels,
                    actionLabel: ActionLabel,
                    detailLabel: AuditDetailText.Translate,
                    fieldLabel: AuditDetailText.FieldLabel,
                    fieldValue: AuditDetailText.FieldValue),
                new UTF8Encoding(true));

            UiNotifier.Success(Loc.F("UaExportDone", "Audit log exported: {0}", path));
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Audit export failed");
            UiNotifier.Error(Loc.F("UaExportFailed", "Export failed: {0}", ex.Message));
        }
    }

    [RelayCommand]
    private async Task VerifyAuditIntegrityAsync()
    {
        if (!_session.Has(AppPermission.ViewAudit) || _integrity == null) return;

        try
        {
            var result = await _integrity.VerifyAsync();
            if (result.Success)
            {
                AuditIntegrityText = result.Anchored
                    ? Loc.F("UaIntegrityOk",
                        "Integrity OK: {0} record(s) verified; {1} not yet anchored.",
                        result.Checked, result.Unanchored)
                    : Loc.F("UaIntegrityNoAnchor",
                        "Hash chain OK ({0} record(s)), but no external anchor file was found.",
                        result.Checked);
            }
            else
            {
                AuditIntegrityText = Loc.F("UaIntegrityFailed",
                    "Integrity check failed at record {0}: {1}",
                    result.BrokenId?.ToString() ?? "—",
                    DescribeIntegrityFailure(result.Failure));
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Verify audit integrity failed");
            AuditIntegrityText = Loc.F("UaIntegrityError", "Integrity check failed: {0}", ex.Message);
        }
    }

    [RelayCommand]
    private async Task SaveAuditPolicyAsync()
    {
        if (_repo == null || !RequireManageUsers()) return;

        try
        {
            var settings = await _repo.GetRuntimeSettingsAsync();
            int before = settings.AuditRetentionDays;
            settings.AuditRetentionDays = Math.Clamp(AuditRetentionDays, 0, 3650);
            AuditRetentionDays = settings.AuditRetentionDays;

            var audit = _logger.Create(AuditActions.SaveRuntimeSettings, "runtime_settings",
                new { AuditRetentionDays = before },
                new { settings.AuditRetentionDays },
                detail: "audit retention policy");

            await _repo.SaveRuntimeSettingsWithAuditAsync(settings, audit);
            await _audit.AnchorAsync(audit);

            AuditPolicyText = settings.AuditRetentionDays == 0
                ? Loc.T("UaPolicyKeepForever", "Audit records are kept forever.")
                : Loc.F("UaPolicySaved", "Audit records older than {0} day(s) will be pruned at startup.",
                    settings.AuditRetentionDays);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Save audit retention policy failed");
            AuditPolicyText = Loc.F("UaPolicySaveFailed", "Save failed: {0}", ex.Message);
        }
    }

    private static string DescribeIntegrityFailure(string? failure) => failure switch
    {
        "content-hash" => Loc.T("UaIntegrityContentHash", "content hash mismatch (record was modified)"),
        "chain-link" => Loc.T("UaIntegrityChainLink", "chain link mismatch (a record was removed or reordered)"),
        "anchor-head-missing" => Loc.T("UaIntegrityHeadMissing", "anchored head record is missing"),
        "anchor-head-mismatch" => Loc.T("UaIntegrityHeadMismatch", "anchored head hash mismatch"),
        "chain-start-missing" => Loc.T("UaIntegrityStartMissing", "the start of the audit chain is missing"),
        "chain-start-gap" => Loc.T("UaIntegrityStartGap", "records between the anchor baseline and the chain were removed"),
        "baseline-link" => Loc.T("UaIntegrityBaselineLink", "the chain does not link to the anchored baseline"),
        "baseline-overlap" => Loc.T("UaIntegrityBaselineOverlap", "records older than the anchored baseline still exist"),
        "anchor-empty-but-entries" => Loc.T("UaIntegrityAnchorEmpty", "the anchor is empty but audit records exist"),
        "anchor-unreadable" => Loc.T("UaIntegrityAnchorUnreadable", "the anchor file exists but cannot be read"),
        _ => Loc.T("UaIntegrityUnknown", "unknown integrity failure")
    };

    [RelayCommand]
    private async Task ClearAuditAsync()
    {
        if (!RequireManageUsers()) return;

        var confirm = UiNotifier.ShowDialog(
            null,
            Loc.T("UaClearConfirm", "Clear the audit log? This cannot be undone and removes traceability."),
            Loc.T("TitleConfirm", "Confirm"),
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No);
        if (confirm != MessageBoxResult.Yes) return;

        int deleted;
        try
        {
            deleted = await _audit.ClearAsync();
        }
        catch (InvalidOperationException)
        {
            // 锚定损坏或与链头失配：拒绝清空。这里必须明说原因，
            // 否则操作员只会以为「点了没反应」，然后换个时间再点一次。
            UiNotifier.ShowDialog(
                null,
                Loc.T("UaClearBlocked", "The audit anchor is damaged or no longer matches the chain head, so clearing was refused. Run the integrity check and repair the anchor first; clearing now would hide tampering evidence."),
                Loc.T("TitleNotice", "Notice"),
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        await _logger.LogAsync(AuditActions.ClearAudit, "audit_entry", detail: $"{deleted} record(s) removed");
        await RefreshAuditAsync();
        UiNotifier.Success(Loc.F("UaCleared", "Cleared {0} record(s).", deleted));
    }

    public void Dispose()
    {
        _session.Changed -= OnSessionChanged;
        App.LanguageChanged -= OnLanguageChanged;
    }
}
