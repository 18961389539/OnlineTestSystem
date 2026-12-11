using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Wpf.Services;
using OnlineTestSystem.Wpf.ViewModels;
using OnlineTestSystem.Wpf.Views.Pages;

namespace OnlineTestSystem.Wpf.Tests;

/// <summary>
/// 用户与审计页的冒烟测试：权限门禁、账号列表、审计列表与字段级前后值展示。
/// 用临时 SQLite 库，走与现场一致的 DatabaseInitializer（含账号播种）。
/// </summary>
[Collection(WpfCollection.Name)]
public class UsersAuditPageTests(WpfDispatcherFixture ui)
{
    private const string DefaultPassword = "123456";
    private const string StrongPassword = "Line#2026ok";

    [Fact]
    public Task Page_WithoutPermission_ShowsFallbackAndHidesTabs()
        => ui.RunAsync(async () =>
        {
            using var env = new AuthEnv();
            var session = new SessionService();
            var logger = new AuditLogger(env.Audit, session);

            using var viewModel = new UsersAuditViewModel(env.Accounts, env.Audit, session, logger);
            var page = new UsersAuditPageView();
            page.Bind(viewModel);

            await viewModel.ActivateAsync();
            Layout(page);

            Assert.False(viewModel.CanManageUsers);
            Assert.False(viewModel.CanViewAudit);
            Assert.False(viewModel.IsAccountsTabVisible);
            Assert.False(viewModel.IsAuditTabVisible);
            Assert.False(viewModel.HasAnyAdminAccess);
            Assert.False(viewModel.ShowAccountsActions);
            Assert.False(viewModel.ShowAuditActions);
            Assert.Empty(viewModel.Users);
            Assert.Empty(viewModel.Entries);

            Assert.Equal(3, viewModel.RoleOptions.Count);
            Assert.Equal(AuditActions.All.Count + 1, viewModel.ActionOptions.Count);
        });

    [Fact]
    public Task Page_AsInspector_DefaultsToAuditTab()
        => ui.RunAsync(async () =>
        {
            using var env = new AuthEnv();
            var session = new SessionService();
            var logger = new AuditLogger(env.Audit, session);

            var login = await env.Accounts.LoginAsync("inspector", DefaultPassword);
            Assert.True(login.Success);
            session.SignIn(login.User!);
            await env.Audit.LogAsync("inspector", "Inspector", AuditActions.Login, "session", detail: "ok");

            using var viewModel = new UsersAuditViewModel(env.Accounts, env.Audit, session, logger);
            var page = new UsersAuditPageView();
            page.Bind(viewModel);

            await viewModel.ActivateAsync();
            Layout(page);

            Assert.False(viewModel.CanManageUsers);
            Assert.True(viewModel.CanViewAudit);
            Assert.False(viewModel.IsAccountsTabVisible);
            Assert.True(viewModel.IsAuditTabVisible);
            Assert.True(viewModel.HasAnyAdminAccess);
            Assert.Equal(1, viewModel.SelectedTabIndex);
            Assert.False(viewModel.ShowAccountsActions);
            Assert.True(viewModel.ShowAuditActions);
            Assert.Empty(viewModel.Users);
            Assert.NotEmpty(viewModel.Entries);

            var tabControl = Descendants<TabControl>(page).Single();
            Assert.Equal(1, tabControl.SelectedIndex);
            var tabs = Descendants<TabItem>(page).ToList();
            Assert.Equal(2, tabs.Count);
            Assert.Equal(Visibility.Collapsed, tabs[0].Visibility);
            Assert.Equal(Visibility.Visible, tabs[1].Visibility);
        });

    [Fact]
    public Task Page_AsAdministrator_ShowsFieldLevelAuditChanges()
        => ui.RunAsync(async () =>
        {
            using var env = new AuthEnv();
            var session = new SessionService();
            var logger = new AuditLogger(env.Audit, session);

            var login = await env.Accounts.LoginAsync("admin", DefaultPassword);
            Assert.True(login.Success);
            session.SignIn(login.User!);

            // 造一条带前后值的审计：先建账号，再改角色
            var created = await env.Accounts.CreateUserAsync("admin", "bob", "Bob", UserRole.Operator, StrongPassword);
            Assert.True(created.Ok);
            int bobId = (await env.Accounts.ListUsersAsync()).Single(x => x.UserName == "bob").Id;
            var updated = await env.Accounts.UpdateUserAsync("admin", bobId, "Bob", UserRole.Inspector, isActive: true);
            Assert.True(updated.Ok);
            await env.Audit.LogAsync("admin", "Administrator", AuditActions.Login, "session", detail: "ok");

            using var viewModel = new UsersAuditViewModel(env.Accounts, env.Audit, session, logger);
            var page = new UsersAuditPageView();
            page.Bind(viewModel);

            await viewModel.ActivateAsync();
            Layout(page);

            Assert.True(viewModel.CanManageUsers);
            Assert.True(viewModel.CanViewAudit);
            Assert.True(viewModel.IsAccountsTabVisible);
            Assert.True(viewModel.IsAuditTabVisible);
            Assert.True(viewModel.HasAnyAdminAccess);
            Assert.Equal(0, viewModel.SelectedTabIndex);
            Assert.True(viewModel.ShowAccountsActions);
            Assert.False(viewModel.ShowAuditActions);
            Assert.False(viewModel.IsNewUserExpanded);
            Assert.Equal(4, viewModel.Users.Count);
            Assert.NotEmpty(viewModel.Entries);

            var userGrid = Descendants<DataGrid>(page).First();
            Assert.True(
                userGrid.Columns.Last().ActualWidth >= 300,
                $"最近登录列宽 {userGrid.Columns.Last().ActualWidth:0.0}；表宽 {userGrid.ActualWidth:0.0}；" +
                $"各列 {string.Join(",", userGrid.Columns.Select(c => $"{c.ActualWidth:0.0}/{c.Width}"))}");

            // 切换标签后页头操作应随之切换
            viewModel.SelectedTabIndex = 1;
            Assert.False(viewModel.ShowAccountsActions);
            Assert.True(viewModel.ShowAuditActions);
            viewModel.SelectedTabIndex = 0;

            // 页头“新增账号”展开新增表单
            viewModel.ShowNewUserFormCommand.Execute(null);
            Assert.True(viewModel.IsNewUserExpanded);

            var row = viewModel.Entries.First(x => x.Entry.Action == AuditActions.UpdateUser);
            viewModel.SelectedEntry = row;

            var roleChange = Assert.Single(viewModel.SelectedChanges);
            Assert.Equal(Loc.T("UaColRole", "Role"), roleChange.Key);
            Assert.Equal(Loc.T("RoleOperator", "Operator"), roleChange.Before);
            Assert.Equal(Loc.T("RoleInspector", "Inspector"), roleChange.After);
            string updateLabel = viewModel.ActionOptions.Single(x => x.Value == AuditActions.UpdateUser).Display;
            Assert.Contains(updateLabel, viewModel.DetailText);
            Assert.True(viewModel.HasSelectedChanges);
            Assert.False(viewModel.ShowNoChangeHint);

            var noChange = viewModel.Entries.First(x => x.Entry.Action == AuditActions.Login);
            viewModel.SelectedEntry = noChange;
            Assert.Empty(viewModel.SelectedChanges);
            Assert.True(viewModel.ShowNoChangeHint);
            string loginLabel = viewModel.ActionOptions.Single(x => x.Value == AuditActions.Login).Display;
            Assert.Contains(loginLabel, viewModel.SelectedEntryMetaText);

            // 选中账号后编辑区应带出显示名与角色
            viewModel.SelectedUser = viewModel.Users.Single(x => x.UserName == "bob");
            Assert.Equal("Bob", viewModel.EditDisplayName);
            Assert.Equal(UserRole.Inspector, viewModel.EditRole!.Value);
            Assert.True(viewModel.EditIsActive);
        });

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var descendant in Descendants<T>(child)) yield return descendant;
        }
    }

    private static void Layout(FrameworkElement element)
    {
        element.Measure(new Size(1600, 1000));
        element.Arrange(new Rect(0, 0, 1600, 1000));
        element.UpdateLayout();
    }

    private sealed class AuthEnv : IDisposable
    {
        private readonly string _dir;

        public AuthEnv()
        {
            _dir = Path.Combine(Path.GetTempPath(), $"ots_uiaudit_{Guid.NewGuid():N}");
            Directory.CreateDirectory(_dir);

            var options = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite($"Data Source={Path.Combine(_dir, "auth.db")}")
                .Options;
            Factory = new TempDbFactory(options);

            using var db = Factory.CreateDbContext();
            DatabaseInitializer.InitializeAsync(db).GetAwaiter().GetResult();

            Audit = new AuditService(Factory);
            Accounts = new UserAccountService(Factory, Audit);
        }

        public TempDbFactory Factory { get; }
        public AuditService Audit { get; }
        public UserAccountService Accounts { get; }

        public void Dispose()
        {
            try
            {
                SqliteConnection.ClearAllPools();
                if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
            }
            catch { }
        }
    }

    private sealed class TempDbFactory(DbContextOptions<AppDbContext> options) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(options);

        public Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(CreateDbContext());
    }
}
