// SPDX-License-Identifier: AGPL-3.0-or-later
// SPDX-FileCopyrightText: Copyright (C) 2026 InoriHimea and contributors

using TimeNotch.Contracts.Spi;
using TimeNotch.Data.Postgres;
using TimeNotch.Data.Sqlite;

namespace TimeNotch.Server;

public static class DataStoreSelector
{
    public static ITimeNotchPlugin CreatePlugin(
        string dataDir,
        IConfiguration configuration,
        Func<string, string?>? getEnv = null)
    {
        var env = getEnv ?? Environment.GetEnvironmentVariable;
        var kind = (env("TIMENOTCH_DATASTORE")
                    ?? configuration["TimeNotch:DataStore"]
                    ?? "sqlite").Trim().ToLowerInvariant();

        switch (kind)
        {
            case "postgres":
            case "postgresql":
            case "pgsql":
            {
                var pgConn = env("TIMENOTCH_POSTGRES_CONNECTION")
                             ?? env("TIMENOTCH_CONNECTION_STRING")
                             ?? configuration.GetConnectionString("Postgres")
                             ?? configuration["TimeNotch:PostgresConnection"];
                if (string.IsNullOrWhiteSpace(pgConn))
                {
                    throw new InvalidOperationException(
                        "TIMENOTCH_DATASTORE=postgres requires TIMENOTCH_POSTGRES_CONNECTION " +
                        "(e.g. 'Host=192.168.1.10;Port=5432;Database=timenotch;Username=timenotch;Password=...').");
                }

                var schema = env("TIMENOTCH_POSTGRES_SCHEMA")
                             ?? configuration["TimeNotch:PostgresSchema"];
                return new PostgresDataStorePlugin(pgConn, schema);
            }

            case "sqlite":
            case "":
            {
                var sqliteConn = env("TIMENOTCH_SQLITE_CONNECTION")
                                 ?? configuration.GetConnectionString("Sqlite")
                                 ?? $"Data Source={Path.Combine(dataDir, "timenotch.db")}";
                return new SqliteDataStorePlugin(sqliteConn);
            }

            default:
                throw new InvalidOperationException(
                    $"Unsupported TIMENOTCH_DATASTORE value '{kind}'. Supported values: sqlite, postgres.");
        }
    }
}
