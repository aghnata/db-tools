DECLARE myCursor CURSOR FOR
    SELECT Id FROM dbo.Orders;

OPEN myCursor;
FETCH NEXT FROM myCursor INTO @id;

CLOSE myCursor;
DEALLOCATE myCursor;
