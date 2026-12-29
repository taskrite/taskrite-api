-- Counts the stored sessions by format and state. Reads only; scans the table twice.
-- See README.md for the order of the scripts and what each one needs.
SET NOCOUNT ON;
IF @@TRANCOUNT<>0 OR (@@OPTIONS & 2)=2
 THROW 50440, 'Use a new session without an open transaction.', 1;
-- RawPossible is an intentionally conservative shape candidate, not canonical Base64 validation.
SELECT COUNT_BIG(*) TotalRows,
 COALESCE(SUM(CONVERT(bigint,CASE WHEN IsRevoked=0 THEN 1 ELSE 0 END)),0) UnrevokedRows,
 COALESCE(SUM(CONVERT(bigint,CASE WHEN IsRevoked=0 AND ExpiresAt>GETDATE() THEN 1 ELSE 0 END)),0) ActiveRows,
 COALESCE(SUM(CONVERT(bigint,CASE WHEN IsRevoked=1 THEN 1 ELSE 0 END)),0) RevokedRows,
 COALESCE(SUM(CONVERT(bigint,CASE WHEN ExpiresAt<=GETDATE() THEN 1 ELSE 0 END)),0) ExpiredRows,
 COALESCE(SUM(CONVERT(bigint,CASE WHEN Shape='SHA' THEN 1 ELSE 0 END)),0) ShaRows,
 COALESCE(SUM(CONVERT(bigint,CASE WHEN Shape='SHA' AND IsRevoked=0 THEN 1 ELSE 0 END)),0) UnrevokedShaRows,
 COALESCE(SUM(CONVERT(bigint,CASE WHEN Shape='HMAC' THEN 1 ELSE 0 END)),0) HmacShapeRows,
 COALESCE(SUM(CONVERT(bigint,CASE WHEN Shape='RAW_POSSIBLE' THEN 1 ELSE 0 END)),0) RawPossibleRows,
 COALESCE(SUM(CONVERT(bigint,CASE WHEN Shape='UNKNOWN' THEN 1 ELSE 0 END)),0) UnknownRows,
 MAX(ExpiresAt) LatestExpiry
FROM dbo.RefreshTokens
CROSS APPLY(SELECT CASE WHEN DATALENGTH(Token)=128 AND Token COLLATE Latin1_General_100_BIN2 NOT LIKE N'%[^0-9a-f]%' THEN 'SHA'
 WHEN LEFT(Token,7) COLLATE Latin1_General_100_BIN2=N'rtf:v1:'
 AND CHARINDEX(N':',Token,8) BETWEEN 9 AND 32
 AND DATALENGTH(Token)=2*(CHARINDEX(N':',Token,8)+64)
 AND SUBSTRING(Token,8,CASE WHEN CHARINDEX(N':',Token,8) BETWEEN 9 AND 32 THEN CHARINDEX(N':',Token,8)-8 ELSE 0 END) COLLATE Latin1_General_100_BIN2 NOT LIKE N'%[^a-z0-9_-]%'
 AND SUBSTRING(Token,8,1) COLLATE Latin1_General_100_BIN2 LIKE N'[a-z0-9]'
 AND RIGHT(Token,64) COLLATE Latin1_General_100_BIN2 NOT LIKE N'%[^0-9a-f]%' THEN 'HMAC'
 WHEN DATALENGTH(Token)=176 AND RIGHT(Token,2)=N'=='
  AND LEFT(Token,86) COLLATE Latin1_General_100_BIN2 NOT LIKE N'%[^A-Za-z0-9+/]%' THEN 'RAW_POSSIBLE'
 ELSE 'UNKNOWN' END Shape) x;
-- Uses the actual Token collation, matching the index. No duplicate values are returned.
SELECT COUNT_BIG(*) DuplicateGroups,COALESCE(SUM(n-1),0) ExtraDuplicateRows
FROM (SELECT COUNT_BIG(*) n FROM dbo.RefreshTokens GROUP BY Token HAVING COUNT_BIG(*)>1) d;
