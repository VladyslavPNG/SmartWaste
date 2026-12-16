USE SmartWasteDB;
GO
-- Міграція: підсумок рейсу та економія відносно об'їзду всіх майданчиків.
-- Запускайте, якщо базу вже створено старим 01_create_db.sql (безпечно запускати повторно).
IF COL_LENGTH('Trips', 'StopsVisited') IS NULL ALTER TABLE Trips ADD StopsVisited INT NOT NULL CONSTRAINT DF_Trips_StopsVisited DEFAULT 0;
IF COL_LENGTH('Trips', 'DurationMin') IS NULL ALTER TABLE Trips ADD DurationMin DECIMAL(8,1) NULL;
IF COL_LENGTH('Trips', 'BaselineStops') IS NULL ALTER TABLE Trips ADD BaselineStops INT NULL;
IF COL_LENGTH('Trips', 'BaselineKm') IS NULL ALTER TABLE Trips ADD BaselineKm DECIMAL(10,3) NULL;
IF COL_LENGTH('Trips', 'BaselineMin') IS NULL ALTER TABLE Trips ADD BaselineMin DECIMAL(8,1) NULL;
IF COL_LENGTH('Trips', 'SavedKm') IS NULL ALTER TABLE Trips ADD SavedKm DECIMAL(10,3) NULL;
IF COL_LENGTH('Trips', 'SavedMin') IS NULL ALTER TABLE Trips ADD SavedMin DECIMAL(8,1) NULL;
GO
