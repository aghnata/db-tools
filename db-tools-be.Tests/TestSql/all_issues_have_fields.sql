SELECT *
FROM   dbo.Orders WITH (NOLOCK)
WHERE  YEAR(OrderDate) = @yr;
