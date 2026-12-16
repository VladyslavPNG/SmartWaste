USE SmartWasteDB;
GO
-- Повне очищення історії рейсів: у календарі рейси, км, точки й економія стануть 0.
-- УВАГА: видаляються й активні рейси (зупиніть їх у застосунку або просто запустіть скрипт).
DELETE FROM TripStops;
DELETE FROM Trips;
DBCC CHECKIDENT ('TripStops', RESEED, 0);
DBCC CHECKIDENT ('Trips', RESEED, 0);
-- Зміни, які система створила автоматично під час рейсів (примітка «Рейс»)
DELETE FROM WorkSchedules WHERE Note = N'Рейс';
GO
