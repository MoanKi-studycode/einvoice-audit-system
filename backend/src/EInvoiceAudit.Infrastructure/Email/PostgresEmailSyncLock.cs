using System.Security.Cryptography;
using EInvoiceAudit.Application.Common.Interfaces;
using Npgsql;

namespace EInvoiceAudit.Infrastructure.Email;

public sealed class PostgresEmailSyncLock : IEmailSyncLock
{
    private const int LockNamespace = 0x45534E43;

    private readonly string _connectionString;

    public PostgresEmailSyncLock(string connectionString)
    {
        _connectionString = connectionString;
    }

    public async Task<IAsyncDisposable?> TryAcquireAsync(Guid configId, CancellationToken cancellationToken = default)
    {
        var key = BitConverter.ToInt32(SHA256.HashData(configId.ToByteArray()), 0);
        var connection = new NpgsqlConnection(_connectionString);
        try
        {
            await connection.OpenAsync(cancellationToken);
            await using var command = new NpgsqlCommand("SELECT pg_try_advisory_lock(@ns, @key)", connection);
            command.Parameters.AddWithValue("ns", LockNamespace);
            command.Parameters.AddWithValue("key", key);
            if (await command.ExecuteScalarAsync(cancellationToken) is true)
            {
                return new Handle(connection, key);
            }
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }

        await connection.DisposeAsync();
        return null;
    }

    private sealed class Handle : IAsyncDisposable
    {
        private readonly NpgsqlConnection _connection;
        private readonly int _key;

        public Handle(NpgsqlConnection connection, int key)
        {
            _connection = connection;
            _key = key;
        }

        public async ValueTask DisposeAsync()
        {
            try
            {
                await using var command = new NpgsqlCommand("SELECT pg_advisory_unlock(@ns, @key)", _connection);
                command.Parameters.AddWithValue("ns", LockNamespace);
                command.Parameters.AddWithValue("key", _key);
                await command.ExecuteScalarAsync();
            }
            finally
            {
                await _connection.DisposeAsync();
            }
        }
    }
}
