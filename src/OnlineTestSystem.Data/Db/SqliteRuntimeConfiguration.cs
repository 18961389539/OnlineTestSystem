using System.Data.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace OnlineTestSystem.Data.Db;

/// <summary>
/// SQLite 运行参数统一定义与连接配置：
/// · journal_mode=WAL 在数据库初始化时持久化启用，提升读写并发与断电恢复可靠性；
/// · synchronous=FULL 保持与默认一致的完整同步落盘保证，不为性能降低持久性；
/// · busy_timeout=5000：与既有业务写入锁/维护闸配合，避免瞬时锁冲突直接报错；
/// · cache_size=-8000：约 8 MB 页缓存，适配 4 GB 内存工控机，避免多连接下占用过高；
/// · wal_autocheckpoint=2000（约 8 MB WAL）：减少产品保存事务触发自动检查点的频率，
///   同时保证 WAL 不会无限增长。
/// 所有由应用创建的连接通过 <see cref="SqlitePragmaConnectionInterceptor"/> 应用同一组参数。
/// </summary>
public static class SqliteRuntimeConfiguration
{
    public const int BusyTimeoutMs = 5000;
    public const int CacheSizeKb = 8000;
    public const int WalAutoCheckpointPages = 2000;
    public const string SynchronousMode = "FULL";

    /// <summary>连接级 PRAGMA（一次往返执行，不含持久化的 journal_mode）。</summary>
    public const string ConnectionPragmas =
        "PRAGMA busy_timeout=5000; " +
        "PRAGMA synchronous=FULL; " +
        "PRAGMA cache_size=-8000; " +
        "PRAGMA wal_autocheckpoint=2000;";

    /// <summary>统一连接字符串：路径、连接池等参数保持一致。</summary>
    public static string BuildConnectionString(string dbPath)
        => new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Pooling = true
        }.ToString();

    /// <summary>统一配置 EF Core SQLite 连接（连接字符串 + 每次打开连接应用 PRAGMA）。</summary>
    public static DbContextOptionsBuilder<AppDbContext> Configure(
        DbContextOptionsBuilder<AppDbContext> builder,
        string dbPath)
        => builder
            .UseSqlite(BuildConnectionString(dbPath))
            .AddInterceptors(new SqlitePragmaConnectionInterceptor());

    /// <summary>非泛型重载：供 AddDbContextFactory / AddDbContext 的配置回调使用。</summary>
    public static DbContextOptionsBuilder Configure(
        DbContextOptionsBuilder builder,
        string dbPath)
        => builder
            .UseSqlite(BuildConnectionString(dbPath))
            .AddInterceptors(new SqlitePragmaConnectionInterceptor());

    /// <summary>在已打开的连接上应用统一运行参数。</summary>
    public static void ApplyConnectionPragmas(DbConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = ConnectionPragmas;
        command.ExecuteNonQuery();
    }

    /// <summary>异步应用统一运行参数（连接打开拦截器使用）。</summary>
    public static async Task ApplyConnectionPragmasAsync(
        DbConnection connection, CancellationToken cancellationToken = default)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = ConnectionPragmas;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>EF Core 连接打开拦截器：让每个新打开的 SQLite 连接自动使用统一运行参数。</summary>
public sealed class SqlitePragmaConnectionInterceptor : DbConnectionInterceptor
{
    public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData)
        => SqliteRuntimeConfiguration.ApplyConnectionPragmas(connection);

    public override Task ConnectionOpenedAsync(
        DbConnection connection,
        ConnectionEndEventData eventData,
        CancellationToken cancellationToken = default)
        => SqliteRuntimeConfiguration.ApplyConnectionPragmasAsync(connection, cancellationToken);
}
