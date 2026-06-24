SELECT col1
FROM   dbo.Orders o WITH (NOLOCK)
WHERE  o.Id = @id;
