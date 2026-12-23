using System.Data;
using System.Data.Common;
using Microsoft.Data.SqlClient;
using MySqlConnector;
using Npgsql;
using Oracle.ManagedDataAccess.Client;

namespace PlantUMESReleaseConsole;

public static class DatabaseConnectionFactory
{
    public static DbConnection Create(DatabaseConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        config.ApplyLegacyOracleUrl();

        return NormalizeProvider(config.Provider) switch
        {
            "oracle" => new OracleConnection(BuildOracleConnectionString(config)),
            "mysql" => new MySqlConnection(BuildMySqlConnectionString(config)),
            "sqlserver" => new SqlConnection(BuildSqlServerConnectionString(config)),
            "vastbase" => new NpgsqlConnection(BuildVastbaseConnectionString(config)),
            _ => throw new InvalidOperationException($"不支持的数据库类型: {config.Provider}")
        };
    }

    public static string ParameterMarker(DatabaseConfig config, string name)
    {
        ArgumentNullException.ThrowIfNull(config);
        return NormalizeProvider(config.Provider) == "oracle" ? ":" + name : "@" + name;
    }

    public static DbParameter AddStringParameter(DbCommand command, string name, string value)
    {
        ArgumentNullException.ThrowIfNull(command);
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.DbType = DbType.String;
        parameter.Direction = ParameterDirection.Input;
        parameter.Value = value;
        command.Parameters.Add(parameter);
        return parameter;
    }

    public static void BindByNameIfNeeded(DbCommand command)
    {
        if (command is OracleCommand oracleCommand)
        {
            oracleCommand.BindByName = true;
        }
    }

    public static string NormalizeProvider(string? provider)
    {
        var value = provider?.Trim().ToLowerInvariant();
        return value switch
        {
            "oracle" => "oracle",
            "mysql" => "mysql",
            "sqlserver" or "sql-server" or "mssql" => "sqlserver",
            "vastbase" or "vastbaseg100" => "vastbase",
            _ => value ?? string.Empty
        };
    }

    private static string BuildOracleConnectionString(DatabaseConfig config)
    {
        return new OracleConnectionStringBuilder
        {
            UserID = config.Username,
            Password = config.Password,
            DataSource = $"{config.Host}:{config.Port}/{config.Database}",
            Pooling = false
        }.ConnectionString;
    }

    private static string BuildMySqlConnectionString(DatabaseConfig config)
    {
        return new MySqlConnectionStringBuilder
        {
            Server = config.Host,
            Port = checked((uint)config.Port),
            Database = config.Database,
            UserID = config.Username,
            Password = config.Password,
            Pooling = false
        }.ConnectionString;
    }

    private static string BuildSqlServerConnectionString(DatabaseConfig config)
    {
        return new SqlConnectionStringBuilder
        {
            DataSource = $"{config.Host},{config.Port}",
            InitialCatalog = config.Database,
            UserID = config.Username,
            Password = config.Password,
            TrustServerCertificate = true,
            Pooling = false
        }.ConnectionString;
    }

    private static string BuildVastbaseConnectionString(DatabaseConfig config)
    {
        return new NpgsqlConnectionStringBuilder
        {
            Host = config.Host,
            Port = config.Port,
            Database = config.Database,
            Username = config.Username,
            Password = config.Password,
            Pooling = false
        }.ConnectionString;
    }
}
