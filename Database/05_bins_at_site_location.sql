USE SmartWasteDB;
GO
-- Бак стоїть на місці свого майданчика: вирівнюємо координати наявних баків
UPDATE p
SET p.Latitude = cs.Latitude, p.Longitude = cs.Longitude
FROM Points p
JOIN ContainerSites cs ON cs.SiteId = p.SiteId
WHERE p.Kind = N'Bin';
GO
