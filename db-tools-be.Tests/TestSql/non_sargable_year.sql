SELECT Id
FROM   dbo.Orders
WHERE  YEAR(OrderDate) = @year;
