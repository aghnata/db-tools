SELECT Id
FROM   dbo.Products
WHERE  CAST(Price AS int) = @price;
