using System.Collections.Generic;
using Microsoft.EntityFrameworkCore;

namespace CheckControl.Core.Data;

/// <summary>Создание и обновление схемы локальной базы данных.</summary>
public static class DbInitializer
{
    private static readonly (string Name, string SqlType)[] RequiredReceiptColumns =
    {
        ("FiscalDocType", "TEXT NULL"),
        ("ShiftNumber", "INTEGER NULL"),
        ("ShopName", "TEXT NULL"),
        ("CashRegisterName", "TEXT NULL"),
        ("SettlementAddress", "TEXT NULL"),
        ("CashierName", "TEXT NULL"),
        ("CashierInn", "TEXT NULL")
    };

    private static readonly (string Name, string SqlType)[] RequiredRowLogColumns =
    {
        ("RawFieldsJson", "TEXT NULL")
    };

    /// <summary>Создаёт файл БД и таблицы, а также добавляет недостающие колонки в существующую БД.</summary>
    public static void EnsureSchema(CheckControlDbContext db)
    {
        db.Database.EnsureCreated();
        EnsureColumns(db, "Receipts", RequiredReceiptColumns);
        EnsureColumns(db, "RowLogs", RequiredRowLogColumns);
        EnsureImportSourceFilesTable(db);
        EnsureIndexes(db);
    }

    private static void EnsureColumns(
        CheckControlDbContext db,
        string tableName,
        IReadOnlyList<(string Name, string SqlType)> requiredColumns)
    {
        var connection = db.Database.GetDbConnection();
        var shouldClose = connection.State != System.Data.ConnectionState.Open;
        if (shouldClose)
        {
            connection.Open();
        }

        try
        {
            var existingColumns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var cmd = connection.CreateCommand())
            {
                cmd.CommandText = $"PRAGMA table_info('{tableName}');";
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    existingColumns.Add(reader.GetString(1));
                }
            }

            if (existingColumns.Count == 0)
            {
                return;
            }

            foreach (var (name, sqlType) in requiredColumns)
            {
                if (!existingColumns.Contains(name))
                {
                    using var alterCmd = connection.CreateCommand();
                    alterCmd.CommandText = $"ALTER TABLE {tableName} ADD COLUMN {name} {sqlType};";
                    alterCmd.ExecuteNonQuery();
                }
            }
        }
        finally
        {
            if (shouldClose)
            {
                connection.Close();
            }
        }
    }

    /// <summary>
    /// Создаёт таблицу снимков исходных файлов в уже существующей БД
    /// (EnsureCreated не добавляет новые таблицы в существующий файл).
    /// </summary>
    private static void EnsureImportSourceFilesTable(CheckControlDbContext db)
    {
        db.Database.ExecuteSqlRaw(@"
CREATE TABLE IF NOT EXISTS ""ImportSourceFiles"" (
    ""ImportPackageId"" INTEGER NOT NULL CONSTRAINT ""PK_ImportSourceFiles"" PRIMARY KEY,
    ""FileName"" TEXT NOT NULL,
    ""Format"" TEXT NOT NULL,
    ""FileHash"" TEXT NOT NULL,
    ""SizeBytes"" INTEGER NOT NULL,
    ""Content"" BLOB NOT NULL,
    CONSTRAINT ""FK_ImportSourceFiles_ImportPackages"" FOREIGN KEY (""ImportPackageId"") REFERENCES ""ImportPackages"" (""Id"") ON DELETE CASCADE
);");
    }

    private static void EnsureIndexes(CheckControlDbContext db)
    {
        db.Database.ExecuteSqlRaw("CREATE INDEX IF NOT EXISTS IX_Receipts_CashierInn ON Receipts (CashierInn);");
    }
}
