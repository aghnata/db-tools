SELECT TOP 10 col1, col2
FROM   dbo.MyTable
WHERE  col1 = @param
ORDER BY col1;
