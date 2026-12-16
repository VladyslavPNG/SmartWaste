SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
GO
USE master;
GO

IF EXISTS (SELECT name FROM sys.databases WHERE name = N'SmartWasteDB')
BEGIN
    ALTER DATABASE SmartWasteDB SET SINGLE_USER WITH ROLLBACK IMMEDIATE;
    DROP DATABASE SmartWasteDB;
END
GO

CREATE DATABASE SmartWasteDB;
GO
USE SmartWasteDB;
GO

-- 1. Ролі (назва + права)
CREATE TABLE Roles (
    RoleId INT IDENTITY(1,1) CONSTRAINT PK_Roles PRIMARY KEY,
    RoleName NVARCHAR(50) NOT NULL CONSTRAINT UQ_Roles_RoleName UNIQUE,
    Permissions NVARCHAR(500) NULL   -- перелік прав (самі права перевіряє застосунок за назвою ролі)
);
GO

-- 2. Користувачі
CREATE TABLE Users (
    UserId INT IDENTITY(1,1) CONSTRAINT PK_Users PRIMARY KEY,
    RoleId INT NOT NULL,
    FullName NVARCHAR(100) NOT NULL,
    Email NVARCHAR(100) NOT NULL CONSTRAINT UQ_Users_Email UNIQUE,
    PasswordHash NVARCHAR(256) NOT NULL,
    Phone NVARCHAR(20) NULL,
    Login NVARCHAR(50) NOT NULL CONSTRAINT UQ_Users_Login UNIQUE,
    IsActive BIT NOT NULL DEFAULT 1,
    CONSTRAINT FK_Users_Roles FOREIGN KEY (RoleId) REFERENCES Roles(RoleId) ON DELETE NO ACTION
);
GO

-- 3. Графік роботи
CREATE TABLE WorkSchedules (
    ScheduleId INT IDENTITY(1,1) CONSTRAINT PK_WorkSchedules PRIMARY KEY,
    UserId INT NOT NULL,
    WorkDate DATE NOT NULL,
    ShiftStart TIME NOT NULL,
    ShiftEnd TIME NOT NULL,
    Note NVARCHAR(250) NULL,
    Status NVARCHAR(20) NOT NULL DEFAULT 'Scheduled'
        CONSTRAINT CK_WorkSchedules_Status CHECK (Status IN ('Scheduled', 'Active', 'Completed', 'DayOff', 'Cancelled')),
    CONSTRAINT FK_WorkSchedules_Users FOREIGN KEY (UserId) REFERENCES Users(UserId) ON DELETE NO ACTION
);
GO

-- 4. Райони
CREATE TABLE Districts (
    DistrictId INT IDENTITY(1,1) CONSTRAINT PK_Districts PRIMARY KEY,
    DistrictName NVARCHAR(100) NOT NULL CONSTRAINT UQ_Districts_DistrictName UNIQUE,
    Population INT NULL CONSTRAINT CK_Districts_Population CHECK (Population >= 0)
);
GO

-- 5. Вулиці (район → вулиця)
CREATE TABLE Streets (
    StreetId INT IDENTITY(1,1) CONSTRAINT PK_Streets PRIMARY KEY,
    DistrictId INT NOT NULL,
    StreetName NVARCHAR(120) NOT NULL,
    CONSTRAINT UQ_Streets_District_Name UNIQUE (DistrictId, StreetName),
    CONSTRAINT FK_Streets_Districts FOREIGN KEY (DistrictId) REFERENCES Districts(DistrictId) ON DELETE NO ACTION
);
GO

-- 6. Контейнерні майданчики (вулиця → майданчик, GPS)
CREATE TABLE ContainerSites (
    SiteId INT IDENTITY(1,1) CONSTRAINT PK_ContainerSites PRIMARY KEY,
    StreetId INT NOT NULL,
    Building NVARCHAR(30) NOT NULL,      -- будинок або орієнтир: «15», «12А»
    Latitude DECIMAL(9,6) NOT NULL,
    Longitude DECIMAL(9,6) NOT NULL,
    CONSTRAINT FK_ContainerSites_Streets FOREIGN KEY (StreetId) REFERENCES Streets(StreetId) ON DELETE NO ACTION
);
GO

-- 7. Точки на мапі: баки (з IoT), депо, сміттєзвалища — одна таблиця Points.
--    Depot/Dump: лише номер (PointId) + GPS (+ назва, основна/активна).
--    Bin: майданчик, тип відходів, об'єм, заповненість, датчик.
CREATE TABLE Points (
    PointId INT IDENTITY(1,1) CONSTRAINT PK_Points PRIMARY KEY,
    Kind NVARCHAR(10) NOT NULL
        CONSTRAINT CK_Points_Kind CHECK (Kind IN (N'Bin', N'Depot', N'Dump')),
    SiteId INT NULL,                          -- лише для Bin
    Title NVARCHAR(200) NULL,                  -- назва депо/звалища (для Bin можна NULL)
    Latitude DECIMAL(9,6) NOT NULL,
    Longitude DECIMAL(9,6) NOT NULL,
    -- поля бака (для Depot/Dump залишаються NULL)
    WasteType NVARCHAR(50) NULL,
    VolumeCapacity INT NULL
        CONSTRAINT CK_Points_Volume CHECK (VolumeCapacity IS NULL OR VolumeCapacity > 0),
    FillLevelPct DECIMAL(5,2) NULL
        CONSTRAINT CK_Points_FillLevel CHECK (FillLevelPct IS NULL OR FillLevelPct BETWEEN 0 AND 100),
    UpdatedAt DATETIME2 NULL,
    SerialNumber NVARCHAR(100) NULL,
    BatteryLevel INT NULL
        CONSTRAINT CK_Points_Battery CHECK (BatteryLevel IS NULL OR BatteryLevel BETWEEN 0 AND 100),
    SensorStatus NVARCHAR(20) NULL
        CONSTRAINT CK_Points_SensorStatus CHECK (SensorStatus IS NULL OR SensorStatus IN (N'Active', N'Inactive', N'Maintenance')),
    IsDefault BIT NOT NULL CONSTRAINT DF_Points_IsDefault DEFAULT 0,  -- основна точка типу Depot/Dump
    IsActive BIT NOT NULL CONSTRAINT DF_Points_IsActive DEFAULT 1,
    CONSTRAINT FK_Points_ContainerSites FOREIGN KEY (SiteId) REFERENCES ContainerSites(SiteId) ON DELETE NO ACTION,
    CONSTRAINT CK_Points_BinNeedsSite CHECK (
        (Kind = N'Bin' AND SiteId IS NOT NULL AND WasteType IS NOT NULL AND VolumeCapacity IS NOT NULL
            AND FillLevelPct IS NOT NULL AND SerialNumber IS NOT NULL) OR
        (Kind IN (N'Depot', N'Dump') AND SiteId IS NULL)
    )
);
GO

CREATE UNIQUE INDEX UQ_Points_SerialNumber ON Points(SerialNumber) WHERE SerialNumber IS NOT NULL;
GO

-- 8. Повідомлення мешканців про бак (посилання на точку-бак)
CREATE TABLE BinReports (
    ReportId INT IDENTITY(1,1) CONSTRAINT PK_BinReports PRIMARY KEY,
    BinId INT NOT NULL CONSTRAINT FK_BinReports_Points REFERENCES Points(PointId),
    Comment NVARCHAR(300) NULL,
    CreatedAt DATETIME2 NOT NULL,
    Status NVARCHAR(10) NOT NULL DEFAULT 'New' CHECK (Status IN ('New', 'Accepted', 'Rejected', 'Resolved'))
);
GO

-- 9. Маршрутні листи: водій, вантажник, час, кілометраж, GPS
CREATE TABLE Trips (
    TripId INT IDENTITY(1,1) CONSTRAINT PK_Trips PRIMARY KEY,
    DriverId INT NOT NULL CONSTRAINT FK_Trips_Driver REFERENCES Users(UserId),
    LoaderId INT NULL CONSTRAINT FK_Trips_Loader REFERENCES Users(UserId),
    Status NVARCHAR(20) NOT NULL DEFAULT 'Active' CHECK (Status IN ('Active', 'Completed', 'Cancelled')),
    StartedAt DATETIME2 NOT NULL,
    FinishedAt DATETIME2 NULL,
    LegStartedAt DATETIME2 NOT NULL,
    FromLatitude DECIMAL(9,6) NOT NULL,
    FromLongitude DECIMAL(9,6) NOT NULL,
    LastLatitude DECIMAL(9,6) NULL,
    LastLongitude DECIMAL(9,6) NULL,
    LastSeenAt DATETIME2 NULL,
    DistanceKm DECIMAL(10,3) NOT NULL DEFAULT 0,
    -- підсумок рейсу: факт і порівняння з об'їздом усіх майданчиків
    StopsVisited INT NOT NULL DEFAULT 0,
    DurationMin DECIMAL(8,1) NULL,
    BaselineStops INT NULL,
    BaselineKm DECIMAL(10,3) NULL,
    BaselineMin DECIMAL(8,1) NULL,
    SavedKm DECIMAL(10,3) NULL,
    SavedMin DECIMAL(8,1) NULL
);
GO

-- 10. Зупинки маршрутного листа (лист ↔ майданчик, багато до багатьох)
CREATE TABLE TripStops (
    StopId INT IDENTITY(1,1) CONSTRAINT PK_TripStops PRIMARY KEY,
    TripId INT NOT NULL CONSTRAINT FK_TripStops_Trips REFERENCES Trips(TripId) ON DELETE CASCADE,
    SequenceOrder INT NOT NULL,
    Kind NVARCHAR(10) NOT NULL CHECK (Kind IN ('Site', 'Dump', 'Depot')),
    SiteId INT NULL CONSTRAINT FK_TripStops_ContainerSites REFERENCES ContainerSites(SiteId) ON DELETE SET NULL,
    Title NVARCHAR(200) NOT NULL,
    Latitude DECIMAL(9,6) NOT NULL,
    Longitude DECIMAL(9,6) NOT NULL,
    Status NVARCHAR(10) NOT NULL DEFAULT 'Pending' CHECK (Status IN ('Pending', 'Arrived', 'Done', 'Skipped')),
    FillSnapshot NVARCHAR(1000) NULL,
    ConfirmedAt DATETIME2 NULL
);
GO

CREATE NONCLUSTERED INDEX IX_WorkSchedules_UserId_Date ON WorkSchedules(UserId, WorkDate);
CREATE NONCLUSTERED INDEX IX_Streets_DistrictId ON Streets(DistrictId);
CREATE NONCLUSTERED INDEX IX_ContainerSites_StreetId ON ContainerSites(StreetId);
CREATE NONCLUSTERED INDEX IX_Points_SiteId ON Points(SiteId) WHERE SiteId IS NOT NULL;
CREATE NONCLUSTERED INDEX IX_Points_FillLevel ON Points(FillLevelPct DESC) WHERE Kind = N'Bin';
CREATE NONCLUSTERED INDEX IX_Points_Kind ON Points(Kind, IsActive, IsDefault);
CREATE NONCLUSTERED INDEX IX_TripStops_Trip ON TripStops(TripId, SequenceOrder);
GO

CREATE VIEW vw_CurrentBinStatus AS
SELECT
    p.PointId AS BinId,
    d.DistrictName,
    CONCAT(st.StreetName, N', ', cs.Building) AS Address,
    p.WasteType,
    p.VolumeCapacity,
    p.Latitude,
    p.Longitude,
    p.FillLevelPct,
    p.UpdatedAt,
    p.SerialNumber AS SensorSerial,
    p.BatteryLevel,
    p.SensorStatus
FROM Points p
JOIN ContainerSites cs ON p.SiteId = cs.SiteId
JOIN Streets st ON cs.StreetId = st.StreetId
JOIN Districts d ON st.DistrictId = d.DistrictId
WHERE p.Kind = N'Bin';
GO

-- Початкові дані: ролі, працівники, райони
INSERT INTO Roles (RoleName, Permissions) VALUES
(N'Адміністратор', N'Усе: налаштування системи, працівники, райони, вулиці, майданчики, баки; плюс права диспетчера'),
(N'Диспетчер', N'Моніторинг баків, маршрутні листи, графіки та картки працівників, повідомлення мешканців'),
(N'Водій', N'Власний маршрутний лист, підтвердження зупинок, передача GPS'),
(N'Вантажник', N'Маршрутний лист бригади (перегляд), власний графік');

INSERT INTO Users (RoleId, FullName, Email, PasswordHash, Phone, Login) VALUES
(1, N'Коваленко Олександр Іванович', 'admin@smartwaste.ua', 'placeholder', '+380501112233', 'admin'),
(2, N'Мельник Ірина Петрівна', 'dispatcher@smartwaste.ua', 'placeholder', '+380672223344', 'dispatcher'),
(3, N'Бондаренко Тарас Миколайович', 'driver1@smartwaste.ua', 'placeholder', '+380933334455', 'driver1'),
(3, N'Ткаченко Андрій Васильович', 'driver2@smartwaste.ua', 'placeholder', '+380974445566', 'driver2'),
(4, N'Савченко Петро Олегович', 'loader1@smartwaste.ua', 'placeholder', '+380661234501', 'loader1'),
(4, N'Литвин Максим Юрійович', 'loader2@smartwaste.ua', 'placeholder', '+380661234502', 'loader2');

INSERT INTO Districts (DistrictName, Population) VALUES
(N'Подільський район', 115000),
(N'Фортечний район', 125000);

-- Депо та звалище — ті самі Points, що й баки (без заповненості/датчика)
INSERT INTO Points (Kind, Title, Latitude, Longitude, IsActive, IsDefault) VALUES
(N'Depot', N'Депо (основне)', 48.500000, 32.250000, 1, 1),
(N'Dump',  N'Сміттєзвалище', 48.476000, 32.213000, 1, 1);
GO

-- Далі виконайте 02_demo_data.sql: вулиці, майданчики, баки з GPS і графіки змін.
