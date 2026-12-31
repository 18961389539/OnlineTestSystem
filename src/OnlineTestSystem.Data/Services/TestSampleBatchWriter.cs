using System.Collections.Concurrent;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Data.Services;

/// <summary>
/// 高频采样明细（test_sample）专用批量写入器。
/// <list type="bullet">
/// <item>列顺序和字段读取写成显式绑定，不再逐行逐字段反射；</item>
/// <item>值在进入写锁前通过 <see cref="Prepare"/> 展平并转成 provider 参数值，锁内只做参数赋值与执行；</item>
/// <item>多行 VALUES 批处理，SQL 文本按批大小缓存并预编译；</item>
/// <item>实际批大小由 <see cref="DefaultBatchSize"/> 控制，经基准测试选型（见注释）。</item>
/// </list>
/// 调用方负责事务边界与按 RunRecId 的幂等检查。
/// </summary>
public static class TestSampleBatchWriter
{
    /// <summary>
    /// 每条 INSERT 的行数，由基准测试选型：2026-12-30 本机（2000 行、单事务、SQLite）
    /// 实测中位数——1 行/条 61ms、8 行 99ms、16 行 188ms、32 行 252ms、64 行 477ms、
    /// 128 行 975ms、256 行 2165ms。多行 VALUES 会让每行 31 列的参数绑定/语句成本随
    /// 参数个数放大，反而明显慢于「单行预编译命令复用」；因此默认 1。
    /// 保留可配置批大小仅用于后续驱动/场景基准对比。
    /// </summary>
    public const int DefaultBatchSize = 1;

    private static readonly string[] ColumnNames =
    {
        "RunRecId", "Step", "Sequence", "Stage", "ElapsedMs",
        "VoltageV", "CurrentA", "PowerW", "FrequencyHz",
        "RawPressureKpa", "VacuumKpa", "FlowLps", "InletPowerW", "InletEfficiencyPct",
        "AmbientTempC", "AmbientHumidityRh", "AmbientPressureKpa",
        "Quality", "QualityReason", "Discarded", "DiscardReason",
        "ProcessedVoltageV", "ProcessedCurrentA", "ProcessedPowerW", "ProcessedFrequencyHz",
        "ProcessedPressureKpa", "ProcessedVacuumKpa", "ProcessedFlowLps", "ProcessedInletEfficiencyPct",
        "DataQualityFlags", "SampledAt"
    };

    private static readonly string InsertPrefix =
        $"INSERT INTO \"test_sample\" ({string.Join(", ", ColumnNames.Select(c => $"\"{c}\""))}) VALUES ";

    private static readonly ConcurrentDictionary<int, string> SqlByBatchSize = new();
    private static int _schemaValidated;

    public static int ColumnCount => ColumnNames.Length;

    /// <summary>
    /// 在获取写锁前调用：把采样行的字段值一次性读出并展平，null 预转成 DBNull，
    /// 锁内参数绑定不再访问实体属性。
    /// </summary>
    public static PreparedSampleBatch Prepare(IReadOnlyList<TestSample> samples)
    {
        ArgumentNullException.ThrowIfNull(samples);
        if (samples.Count == 0) return PreparedSampleBatch.Empty;

        int columns = ColumnNames.Length;
        var values = new object?[checked(samples.Count * columns)];
        int offset = 0;
        for (int i = 0; i < samples.Count; i++)
        {
            TestSample s = samples[i];
            values[offset++] = s.RunRecId;
            values[offset++] = s.Step;
            values[offset++] = s.Sequence;
            values[offset++] = s.Stage;
            values[offset++] = s.ElapsedMs;
            values[offset++] = s.VoltageV;
            values[offset++] = s.CurrentA;
            values[offset++] = s.PowerW;
            values[offset++] = s.FrequencyHz;
            values[offset++] = s.RawPressureKpa;
            values[offset++] = s.VacuumKpa;
            values[offset++] = s.FlowLps;
            values[offset++] = s.InletPowerW;
            values[offset++] = s.InletEfficiencyPct;
            values[offset++] = s.AmbientTempC;
            values[offset++] = s.AmbientHumidityRh;
            values[offset++] = s.AmbientPressureKpa;
            values[offset++] = s.Quality;
            values[offset++] = s.QualityReason;
            values[offset++] = s.Discarded;
            values[offset++] = s.DiscardReason;
            values[offset++] = s.ProcessedVoltageV;
            values[offset++] = s.ProcessedCurrentA;
            values[offset++] = s.ProcessedPowerW;
            values[offset++] = s.ProcessedFrequencyHz;
            values[offset++] = s.ProcessedPressureKpa;
            values[offset++] = s.ProcessedVacuumKpa;
            values[offset++] = s.ProcessedFlowLps;
            values[offset++] = s.ProcessedInletEfficiencyPct;
            values[offset++] = s.DataQualityFlags;
            values[offset++] = s.SampledAt;
        }

        for (int i = 0; i < values.Length; i++)
            values[i] ??= DBNull.Value;

        return new PreparedSampleBatch(samples.Count, values);
    }

    /// <summary>
    /// 校验显式列清单与 EF 模型一致：模型新增/改名/改列映射时直接报错，
    /// 避免批处理悄悄漏写字段。
    /// </summary>
    public static void ValidateSchema(IModel model)
    {
        if (Volatile.Read(ref _schemaValidated) == 1) return;

        var entityType = model.FindEntityType(typeof(TestSample))
            ?? throw new InvalidOperationException("TestSample entity is not configured in the model.");
        var expected = new HashSet<string>(ColumnNames, StringComparer.Ordinal);
        int insertable = 0;
        foreach (IProperty property in entityType.GetProperties())
        {
            if (IsStoreGeneratedKey(property)) continue;
            insertable++;
            string column = property.GetColumnName();
            if (!expected.Contains(property.Name)
                || !string.Equals(column, property.Name, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"TestSample property '{property.Name}' (column '{column}') does not match the explicit " +
                    "column bindings in TestSampleBatchWriter. Update TestSampleBatchWriter columns.");
            }
        }
        if (insertable != ColumnNames.Length)
        {
            throw new InvalidOperationException(
                $"TestSample has {insertable} insertable properties but TestSampleBatchWriter binds {ColumnNames.Length}.");
        }

        Volatile.Write(ref _schemaValidated, 1);
    }

    public static Task WriteAsync(
        System.Data.Common.DbConnection connection,
        System.Data.Common.DbTransaction transaction,
        PreparedSampleBatch batch,
        CancellationToken ct = default)
        => WriteAsync(connection, transaction, batch, DefaultBatchSize, ct);

    /// <summary>
    /// 在一个调用方事务内批量写入采样行。批大小可显式指定（用于基准测试与调优）；
    /// 满批复用同一条预编译命令，末尾不足一批单独执行一次。
    /// </summary>
    public static async Task WriteAsync(
        System.Data.Common.DbConnection connection,
        System.Data.Common.DbTransaction transaction,
        PreparedSampleBatch batch,
        int batchSize,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentNullException.ThrowIfNull(batch);
        if (batchSize < 1) throw new ArgumentOutOfRangeException(nameof(batchSize));

        int totalRows = batch.Count;
        if (totalRows == 0) return;

        int columns = ColumnNames.Length;
        object?[] values = batch.Values;
        int rowIndex = 0;

        if (totalRows >= batchSize)
        {
            await using var fullCommand = await CreatePreparedCommandAsync(connection, transaction, batchSize, ct);
            var fullParameters = fullCommand.Parameters;
            while (totalRows - rowIndex >= batchSize)
            {
                ct.ThrowIfCancellationRequested();
                BindRows(fullParameters, values, rowIndex * columns, batchSize, columns);
                await fullCommand.ExecuteNonQueryAsync(ct);
                rowIndex += batchSize;
            }
        }

        int remaining = totalRows - rowIndex;
        if (remaining > 0)
        {
            ct.ThrowIfCancellationRequested();
            await using var tailCommand = await CreatePreparedCommandAsync(connection, transaction, remaining, ct);
            BindRows(tailCommand.Parameters, values, rowIndex * columns, remaining, columns);
            await tailCommand.ExecuteNonQueryAsync(ct);
        }
    }

    private static async Task<System.Data.Common.DbCommand> CreatePreparedCommandAsync(
        System.Data.Common.DbConnection connection,
        System.Data.Common.DbTransaction transaction,
        int rows,
        CancellationToken ct)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = SqlByBatchSize.GetOrAdd(rows, BuildSql);

        int parameterCount = rows * ColumnNames.Length;
        for (int i = 0; i < parameterCount; i++)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = ParameterName(i);
            command.Parameters.Add(parameter);
        }

        try
        {
            await command.PrepareAsync(ct);
            return command;
        }
        catch
        {
            await command.DisposeAsync();
            throw;
        }
    }

    private static void BindRows(
        System.Data.Common.DbParameterCollection parameters,
        object?[] values,
        int valueOffset,
        int rows,
        int columns)
    {
        int count = rows * columns;
        for (int i = 0; i < count; i++)
            parameters[i].Value = values[valueOffset + i];
    }

    private static string ParameterName(int index) => "$p" + index.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static string BuildSql(int rows)
    {
        var sb = new StringBuilder(InsertPrefix.Length + rows * ColumnNames.Length * 8);
        sb.Append(InsertPrefix);
        int parameterIndex = 0;
        for (int row = 0; row < rows; row++)
        {
            if (row > 0) sb.Append(", ");
            sb.Append('(');
            for (int column = 0; column < ColumnNames.Length; column++)
            {
                if (column > 0) sb.Append(", ");
                sb.Append("$p").Append(parameterIndex++);
            }
            sb.Append(')');
        }
        return sb.ToString();
    }

    private static bool IsStoreGeneratedKey(IProperty property)
    {
        if (!property.IsPrimaryKey()) return false;
        Type type = property.ClrType;
        bool integral = type == typeof(long) || type == typeof(int)
                        || type == typeof(short) || type == typeof(byte);
        return integral && property.ValueGenerated.HasFlag(ValueGenerated.OnAdd);
    }
}

/// <summary>锁外准备好的采样写入批次：行数 + 按列顺序展平的 provider 参数值。</summary>
public sealed class PreparedSampleBatch
{
    public static readonly PreparedSampleBatch Empty = new(0, Array.Empty<object?>());

    internal PreparedSampleBatch(int count, object?[] values)
    {
        Count = count;
        Values = values;
    }

    public int Count { get; }

    internal object?[] Values { get; }
}
