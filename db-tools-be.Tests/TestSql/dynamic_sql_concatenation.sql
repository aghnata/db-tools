SET @sql = 'SELECT * FROM dbo.Orders WHERE Name = ' + @name;
EXEC sp_executesql @sql;
