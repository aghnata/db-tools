SELECT Id
FROM   dbo.Orders
WHERE  CustomerId NOT IN (
    SELECT Id
    FROM   dbo.Customers
    WHERE  IsActive = 0
);
