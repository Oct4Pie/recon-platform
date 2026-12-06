-- One row per side and configured key, even when a side contains duplicate keys.
WITH SideGroups AS
(
    SELECT Side, Kind,
        CASE WHEN @UseId = 1 THEN ExternalId ELSE N'' END AS ExternalId,
        CASE WHEN @UseAccount = 1 THEN Account ELSE N'' END AS Account,
        CASE WHEN @UseSecurity = 1 THEN Security ELSE N'' END AS Security,
        COUNT(*) AS GroupCount, MIN(Quantity) AS Quantity, MIN(Price) AS Price,
        MIN(Settlement) AS Settlement
    FROM dbo.Records
    WHERE BusinessDate = @Date
    GROUP BY Side, Kind,
        CASE WHEN @UseId = 1 THEN ExternalId ELSE N'' END,
        CASE WHEN @UseAccount = 1 THEN Account ELSE N'' END,
        CASE WHEN @UseSecurity = 1 THEN Security ELSE N'' END
)
SELECT COALESCE(i.Kind, e.Kind) AS Kind, COALESCE(i.ExternalId, e.ExternalId) AS ExternalId,
       COALESCE(i.Account, e.Account) AS Account, COALESCE(i.Security, e.Security) AS Security,
       ISNULL(i.GroupCount, 0) AS InternalCount, ISNULL(e.GroupCount, 0) AS ExternalCount,
       CASE WHEN i.GroupCount = 1 THEN i.Quantity END AS InternalQuantity,
       CASE WHEN e.GroupCount = 1 THEN e.Quantity END AS ExternalQuantity,
       CASE WHEN i.GroupCount = 1 THEN i.Price END AS InternalPrice,
       CASE WHEN e.GroupCount = 1 THEN e.Price END AS ExternalPrice,
       CASE WHEN i.GroupCount = 1 THEN i.Settlement END AS InternalSettlement,
       CASE WHEN e.GroupCount = 1 THEN e.Settlement END AS ExternalSettlement,
       CASE WHEN i.GroupCount IS NULL THEN 1 WHEN e.GroupCount IS NULL THEN 2 ELSE 0 END
       + CASE WHEN i.GroupCount > 1 OR e.GroupCount > 1 THEN 4 ELSE 0 END
       + CASE WHEN i.GroupCount = 1 AND e.GroupCount = 1 THEN
         CASE WHEN ABS(i.Quantity - e.Quantity) > @Quantity THEN 8 ELSE 0 END
         + CASE WHEN ABS(i.Price - e.Price) > @Price THEN 16 ELSE 0 END
         + CASE WHEN ABS(DATEDIFF(day, i.Settlement, e.Settlement)) > @Settlement THEN 32 ELSE 0 END
         ELSE 0 END AS Flags
INTO #Outcomes
FROM (SELECT * FROM SideGroups WHERE Side = 0) i
FULL OUTER JOIN (SELECT * FROM SideGroups WHERE Side = 1) e
    ON i.Kind = e.Kind AND i.ExternalId = e.ExternalId
    AND i.Account = e.Account AND i.Security = e.Security
OPTION (RECOMPILE);

INSERT dbo.Breaks (RunId, Kind, ExternalId, Account, Security, Flags, [Status],
    InternalCount, ExternalCount, InternalQuantity, ExternalQuantity, InternalPrice,
    ExternalPrice, InternalSettlement, ExternalSettlement)
SELECT @Run, Kind, ExternalId, Account, Security, Flags, 0,
    InternalCount, ExternalCount, InternalQuantity, ExternalQuantity, InternalPrice,
    ExternalPrice, InternalSettlement, ExternalSettlement
FROM #Outcomes
WHERE Flags <> 0;

SELECT COALESCE(SUM(CASE WHEN Flags = 0 THEN 1 ELSE 0 END), 0),
       COALESCE(SUM(CASE WHEN Flags <> 0 THEN 1 ELSE 0 END), 0),
       COALESCE(SUM(InternalCount), 0), COALESCE(SUM(ExternalCount), 0)
FROM #Outcomes;
DROP TABLE #Outcomes;
