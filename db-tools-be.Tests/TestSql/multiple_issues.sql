SELECT *
FROM   dbo.Orders WITH (NOLOCK)
WHERE  Name LIKE '%smith'
ORDER BY OrderDate;
