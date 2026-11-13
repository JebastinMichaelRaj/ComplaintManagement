using System.Collections.Concurrent;
using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Reflection;
using Microsoft.Data.SqlClient;

namespace ComplaintManagement.Web.Data;

/// <summary>A rule violation raised by a stored procedure (THROW 50001-50099) or by service validation.</summary>
public class BusinessRuleException : Exception
{
    public BusinessRuleException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>Thrown when the signed-in user may not act on a resource (mapped to HTTP 403).</summary>
public sealed class ForbiddenException : Exception
{
    public ForbiddenException(string message) : base(message) { }
}

/// <summary>Table-valued parameter wrapper, e.g. new TvpParam("dbo.IdList", table).</summary>
public sealed record TvpParam(string TypeName, DataTable Table)
{
    public static TvpParam IdList(IEnumerable<int> ids)
    {
        var table = new DataTable();
        table.Columns.Add("Id", typeof(int));
        foreach (var id in ids.Distinct()) table.Rows.Add(id);
        return new TvpParam("dbo.IdList", table);
    }
}

/// <summary>
/// The single gateway to SQL Server. Every call is CommandType.StoredProcedure with SqlParameters,
/// so no SQL text is ever built in application code and injection is structurally impossible.
/// </summary>
public interface IStoredProcedureExecutor
{
    Task<List<T>> QueryAsync<T>(string procedure, object? parameters = null, CancellationToken ct = default) where T : new();
    Task<T?> QueryFirstOrDefaultAsync<T>(string procedure, object? parameters = null, CancellationToken ct = default) where T : class, new();
    Task<T?> ExecuteScalarAsync<T>(string procedure, object? parameters = null, CancellationToken ct = default);
    Task ExecuteAsync(string procedure, object? parameters = null, CancellationToken ct = default);
    /// <summary>For procedures returning several result sets; the callback advances with NextResultAsync.</summary>
    Task<TResult> ReadMultipleAsync<TResult>(string procedure, object? parameters,
        Func<DbDataReader, CancellationToken, Task<TResult>> read, CancellationToken ct = default);
}

public sealed class SqlStoredProcedureExecutor : IStoredProcedureExecutor
{
    private readonly string _connectionString;
    public SqlStoredProcedureExecutor(string connectionString) => _connectionString = connectionString;

    public Task<List<T>> QueryAsync<T>(string procedure, object? parameters = null, CancellationToken ct = default) where T : new()
        => ReadMultipleAsync(procedure, parameters, (r, token) => RowMapper.ReadAllAsync<T>(r, token), ct);

    public async Task<T?> QueryFirstOrDefaultAsync<T>(string procedure, object? parameters = null, CancellationToken ct = default) where T : class, new()
        => (await QueryAsync<T>(procedure, parameters, ct)).FirstOrDefault();

    public async Task<T?> ExecuteScalarAsync<T>(string procedure, object? parameters = null, CancellationToken ct = default)
    {
        return await RunAsync(procedure, parameters, async cmd =>
        {
            var value = await cmd.ExecuteScalarAsync(ct);
            return value is null or DBNull ? default : (T)RowMapper.Convert(value, typeof(T))!;
        }, ct);
    }

    public Task ExecuteAsync(string procedure, object? parameters = null, CancellationToken ct = default)
        => RunAsync<object?>(procedure, parameters, async cmd => { await cmd.ExecuteNonQueryAsync(ct); return null; }, ct);

    public Task<TResult> ReadMultipleAsync<TResult>(string procedure, object? parameters,
        Func<DbDataReader, CancellationToken, Task<TResult>> read, CancellationToken ct = default)
        => RunAsync(procedure, parameters, async cmd =>
        {
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            return await read(reader, ct);
        }, ct);

    private async Task<TResult> RunAsync<TResult>(string procedure, object? parameters, Func<SqlCommand, Task<TResult>> action, CancellationToken ct)
    {
        await using var connection = new SqlConnection(_connectionString);
        await using var command = new SqlCommand(procedure, connection) { CommandType = CommandType.StoredProcedure, CommandTimeout = 30 };
        AddParameters(command, parameters);
        try
        {
            await connection.OpenAsync(ct);
            return await action(command);
        }
        catch (SqlException ex) when (ex.Number is >= 50001 and <= 50099)
        {
            // Our own THROW codes carry safe, user-presentable messages.
            throw new BusinessRuleException(ex.Message, ex);
        }
    }

    private static void AddParameters(SqlCommand command, object? parameters)
    {
        if (parameters is null) return;
        foreach (var prop in parameters.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            var name = "@" + prop.Name;
            var value = prop.GetValue(parameters);
            if (value is TvpParam tvp)
            {
                command.Parameters.Add(new SqlParameter(name, SqlDbType.Structured) { TypeName = tvp.TypeName, Value = tvp.Table });
                continue;
            }
            if (value is Enum e)   // byte-backed enums (priority) go as tinyint, the rest as their text name
                value = Enum.GetUnderlyingType(e.GetType()) == typeof(byte) ? Convert.ToByte(e) : e.ToString();
            command.Parameters.Add(new SqlParameter(name, value ?? DBNull.Value));
        }
    }
}

/// <summary>Minimal reflection-based row mapper (column name -> property name, case-insensitive).</summary>
public static class RowMapper
{
    private static readonly ConcurrentDictionary<Type, Dictionary<string, PropertyInfo>> PropertyCache = new();

    public static async Task<List<T>> ReadAllAsync<T>(DbDataReader reader, CancellationToken ct) where T : new()
    {
        var props = PropertyCache.GetOrAdd(typeof(T), t => t.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.CanWrite).ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase));
        // Resolve column -> property once per result set, not once per row.
        var map = new List<(int Ordinal, PropertyInfo Property)>();
        for (var i = 0; i < reader.FieldCount; i++)
            if (props.TryGetValue(reader.GetName(i), out var p)) map.Add((i, p));

        var list = new List<T>();
        while (await reader.ReadAsync(ct))
        {
            var item = new T();
            foreach (var (ordinal, property) in map)
            {
                var raw = reader.GetValue(ordinal);
                if (raw is DBNull)
                {
                    // Leave non-nullable value types at their default.
                    continue;
                }
                property.SetValue(item, Convert(raw, property.PropertyType));
            }
            list.Add(item);
        }
        return list;
    }

    public static object? Convert(object value, Type target)
    {
        var type = Nullable.GetUnderlyingType(target) ?? target;
        if (type.IsEnum)
            return value is string s ? Enum.Parse(type, s, ignoreCase: true) : Enum.ToObject(type, value);
        if (type == typeof(DateTime) && value is DateTime dt)
            return DateTime.SpecifyKind(dt, DateTimeKind.Utc);   // every datetime2 column is stored as UTC
        if (type.IsInstanceOfType(value)) return value;
        return System.Convert.ChangeType(value, type, CultureInfo.InvariantCulture);
    }
}
