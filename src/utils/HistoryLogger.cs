using System.IO;
using System.Text;
using System.Globalization;
using Microsoft.Data.Sqlite;
using CsvHelper;

using LiveCaptionsTranslator.models;

namespace LiveCaptionsTranslator.utils
{
    public static class SQLiteHistoryLogger
    {
        public static readonly string CONNECTION_STRING = "Data Source=translation_history.db;Pooling=True;";

        private static SqliteConnection? _sharedConnection;
        private static readonly SemaphoreSlim _dbGate = new(1, 1);

        static SQLiteHistoryLogger()
        {
            InitializeDatabase();
        }

        private static void InitializeDatabase()
        {
            _dbGate.Wait();
            try
            {
                var conn = GetConnectionUnsafe();
                using (var pragma = new SqliteCommand("PRAGMA journal_mode=WAL; PRAGMA busy_timeout=3000;", conn))
                {
                    pragma.ExecuteNonQuery();
                }

                using var command = new SqliteCommand(@"
                    CREATE TABLE IF NOT EXISTS TranslationHistory (
                        Id INTEGER PRIMARY KEY AUTOINCREMENT,
                        Timestamp TEXT,
                        SourceText TEXT,
                        TranslatedText TEXT,
                        TargetLanguage TEXT,
                        ApiUsed TEXT
                    );", conn);
                command.ExecuteNonQuery();
            }
            finally
            {
                _dbGate.Release();
            }
        }

        private static SqliteConnection GetConnectionUnsafe()
        {
            if (_sharedConnection == null)
            {
                _sharedConnection = new SqliteConnection(CONNECTION_STRING);
                _sharedConnection.Open();
            }
            else if (_sharedConnection.State != System.Data.ConnectionState.Open)
            {
                try
                {
                    _sharedConnection.Open();
                }
                catch
                {
                    _sharedConnection.Dispose();
                    _sharedConnection = new SqliteConnection(CONNECTION_STRING);
                    _sharedConnection.Open();
                }
            }
            return _sharedConnection;
        }

        public static async Task LogTranslation(string sourceText, string translatedText,
            string targetLanguage, string apiUsed, CancellationToken token = default)
        {
            await _dbGate.WaitAsync(token);
            try
            {
                const string insertQuery = @"
                    INSERT INTO TranslationHistory (Timestamp, SourceText, TranslatedText, TargetLanguage, ApiUsed)
                    VALUES (@Timestamp, @SourceText, @TranslatedText, @TargetLanguage, @ApiUsed)";

                using var command = new SqliteCommand(insertQuery, GetConnectionUnsafe());
                command.Parameters.AddWithValue("@Timestamp", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                command.Parameters.AddWithValue("@SourceText", sourceText);
                command.Parameters.AddWithValue("@TranslatedText", translatedText);
                command.Parameters.AddWithValue("@TargetLanguage", targetLanguage);
                command.Parameters.AddWithValue("@ApiUsed", apiUsed);
                await command.ExecuteNonQueryAsync(token);
            }
            finally
            {
                _dbGate.Release();
            }
        }

        public static async Task<(List<TranslationHistoryEntry>, int)> LoadHistoryAsync(
            int page, int maxRow, string searchText, CancellationToken token = default)
        {
            await _dbGate.WaitAsync(token);
            try
            {
                var conn = GetConnectionUnsafe();
                var history = new List<TranslationHistoryEntry>();
                int totalCount;
                using (var command = new SqliteCommand(@"
                    SELECT COUNT(*)
                    FROM TranslationHistory
                    WHERE SourceText LIKE @search OR TranslatedText LIKE @search", conn))
                {
                    command.Parameters.AddWithValue("@search", $"%{searchText}%");
                    totalCount = Convert.ToInt32(await command.ExecuteScalarAsync(token));
                }

                int maxPage = Math.Max(1, (int)Math.Ceiling(totalCount / (double)maxRow));
                int offset = Math.Max(0, (page - 1) * maxRow);

                using (var command = new SqliteCommand(@"
                    SELECT Timestamp, SourceText, TranslatedText, TargetLanguage, ApiUsed
                    FROM TranslationHistory
                    WHERE SourceText LIKE @search OR TranslatedText LIKE @search
                    ORDER BY Id DESC
                    LIMIT @maxRow OFFSET @offset", conn))
                {
                    command.Parameters.AddWithValue("@search", $"%{searchText}%");
                    command.Parameters.AddWithValue("@maxRow", maxRow);
                    command.Parameters.AddWithValue("@offset", offset);

                    using var reader = await command.ExecuteReaderAsync(token);
                    while (await reader.ReadAsync(token))
                    {
                        string unixTime = reader.GetString(reader.GetOrdinal("Timestamp"));
                        DateTime localTime = DateTime.Now;
                        if (double.TryParse(unixTime, NumberStyles.Any, CultureInfo.InvariantCulture, out double sec))
                            localTime = DateTimeOffset.FromUnixTimeSeconds((long)sec).LocalDateTime;

                        history.Add(new TranslationHistoryEntry
                        {
                            Timestamp = localTime.ToString("MM/dd HH:mm"),
                            TimestampFull = localTime.ToString("MM/dd/yy, HH:mm:ss"),
                            SourceText = reader.GetString(reader.GetOrdinal("SourceText")),
                            TranslatedText = reader.GetString(reader.GetOrdinal("TranslatedText")),
                            TargetLanguage = reader.GetString(reader.GetOrdinal("TargetLanguage")),
                            ApiUsed = reader.GetString(reader.GetOrdinal("ApiUsed"))
                        });
                    }
                }
                return (history, maxPage);
            }
            finally
            {
                _dbGate.Release();
            }
        }

        public static async Task ClearHistory(CancellationToken token = default)
        {
            await _dbGate.WaitAsync(token);
            try
            {
                const string q = "DELETE FROM TranslationHistory; DELETE FROM sqlite_sequence WHERE NAME='TranslationHistory'";
                using var command = new SqliteCommand(q, GetConnectionUnsafe());
                await command.ExecuteNonQueryAsync(token);
            }
            finally
            {
                _dbGate.Release();
            }
        }

        public static async Task<string> LoadLastSourceText(CancellationToken token = default)
        {
            await _dbGate.WaitAsync(token);
            try
            {
                using var command = new SqliteCommand("SELECT SourceText FROM TranslationHistory ORDER BY Id DESC LIMIT 1", GetConnectionUnsafe());
                using var reader = await command.ExecuteReaderAsync(token);
                return await reader.ReadAsync(token) ? reader.GetString(0) : string.Empty;
            }
            finally
            {
                _dbGate.Release();
            }
        }

        public static async Task<TranslationHistoryEntry?> LoadLastTranslation(CancellationToken token = default)
        {
            await _dbGate.WaitAsync(token);
            try
            {
                const string q = @"
                    SELECT Timestamp, SourceText, TranslatedText, TargetLanguage, ApiUsed
                    FROM TranslationHistory
                    ORDER BY Id DESC
                    LIMIT 1";
                using var command = new SqliteCommand(q, GetConnectionUnsafe());
                using var reader = await command.ExecuteReaderAsync(token);
                if (await reader.ReadAsync(token))
                {
                    string unixTime = reader.GetString(0);
                    DateTime localTime = DateTime.Now;
                    if (double.TryParse(unixTime, NumberStyles.Any, CultureInfo.InvariantCulture, out double sec))
                        localTime = DateTimeOffset.FromUnixTimeSeconds((long)sec).LocalDateTime;

                    return new TranslationHistoryEntry
                    {
                        Timestamp = localTime.ToString("MM/dd HH:mm"),
                        TimestampFull = localTime.ToString("MM/dd/yy, HH:mm:ss"),
                        SourceText = reader.GetString(1),
                        TranslatedText = reader.GetString(2),
                        TargetLanguage = reader.GetString(3),
                        ApiUsed = reader.GetString(4)
                    };
                }
                return null;
            }
            finally
            {
                _dbGate.Release();
            }
        }

        public static async Task DeleteLastTranslation(CancellationToken token = default)
        {
            await _dbGate.WaitAsync(token);
            try
            {
                using var command = new SqliteCommand(@"
                    DELETE FROM TranslationHistory
                    WHERE Id IN (SELECT Id FROM TranslationHistory ORDER BY Id DESC LIMIT 1)",
                    GetConnectionUnsafe());
                await command.ExecuteNonQueryAsync(token);
            }
            finally
            {
                _dbGate.Release();
            }
        }

        public static async Task ExportToCSV(string filePath, CancellationToken token = default)
        {
            List<TranslationHistoryEntry> history = new();
            await _dbGate.WaitAsync(token);
            try
            {
                const string q = @"
                    SELECT Timestamp, SourceText, TranslatedText, TargetLanguage, ApiUsed
                    FROM TranslationHistory
                    ORDER BY Id DESC";
                using var command = new SqliteCommand(q, GetConnectionUnsafe());
                using var reader = await command.ExecuteReaderAsync(token);
                while (await reader.ReadAsync(token))
                {
                    string unixTime = reader.GetString(0);
                    DateTime localTime = DateTime.Now;
                    if (double.TryParse(unixTime, NumberStyles.Any, CultureInfo.InvariantCulture, out double sec))
                        localTime = DateTimeOffset.FromUnixTimeSeconds((long)sec).LocalDateTime;

                    history.Add(new TranslationHistoryEntry
                    {
                        Timestamp = localTime.ToString("MM/dd HH:mm"),
                        TimestampFull = localTime.ToString("MM/dd/yy, HH:mm:ss"),
                        SourceText = reader.GetString(1),
                        TranslatedText = reader.GetString(2),
                        TargetLanguage = reader.GetString(3),
                        ApiUsed = reader.GetString(4)
                    });
                }
            }
            finally
            {
                _dbGate.Release();
            }

            using var writer = new StreamWriter(filePath, false, new UTF8Encoding(true));
            using var csvWriter = new CsvWriter(writer, CultureInfo.InvariantCulture);
            await csvWriter.WriteRecordsAsync(history, token);
        }
    }
}
