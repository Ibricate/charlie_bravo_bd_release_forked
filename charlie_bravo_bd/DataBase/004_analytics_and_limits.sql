-- Таблица пользовательских контрольных значений и лимитов (пп. 4 и 5)
IF OBJECT_ID(N'dbo.UserControlLimits', N'U') IS NULL
CREATE TABLE dbo.UserControlLimits (
    Id INT IDENTITY(1,1) NOT NULL PRIMARY KEY,
    Name NVARCHAR(150) NOT NULL,                 -- Название контрольного значения (напр. "Лимит ПСН на год")
    TaxSystemCode INT NULL,                      -- NULL = по всем СНО, иначе код СНО (1, 2, 4, 16, 32)
    PeriodType NVARCHAR(20) NOT NULL,            -- 'Year' (календарный год) или 'CustomPeriod' (выбранный период)
    LimitAmountKopecks BIGINT NOT NULL,          -- Заданный пользователем лимит в копейках
    WarningThresholdPercent INT NOT NULL DEFAULT 80, -- Порог предупреждения о приближении (в %)
    IsActive BIT NOT NULL DEFAULT 1,
    UpdatedAt DATETIMEOFFSET NOT NULL DEFAULT SYSDATETIMEOFFSET(),
    CONSTRAINT FK_UserControlLimits_TaxSystems
        FOREIGN KEY (TaxSystemCode) REFERENCES dbo.TaxSystems (Code)
);
GO

-- Контрольный лимит по умолчанию (60 млн руб. для патента / порога НДС)
IF NOT EXISTS (SELECT 1 FROM dbo.UserControlLimits)
BEGIN
    INSERT INTO dbo.UserControlLimits (Name, TaxSystemCode, PeriodType, LimitAmountKopecks, WarningThresholdPercent)
    VALUES (N'Годовой лимит выручки (ПСН)', 32, N'Year', 6000000000, 80);
END;
GO
