-- Stage 0: legacy-shaped rows at the Phase31 schema (synthetic; scratch copy only)
begin;
-- waiter user with Waiter role (role id 3)
create temp table u as select * from "Users" where "Id"=1;
update u set "Id"=2,"Username"='seed.waiter',"NormalizedUsername"='SEED.WAITER',"DisplayName"='Seed Waiter';
insert into "Users" select * from u;
insert into "UserRoles" ("UserId","RoleId") values (2,3);
-- merged tables: T2 and T3 are merged into T1 (19)
update "Tables" set "MergedIntoTableId"=19 where "Id" in (20,21);
-- dine-in orders on T1 (active, LastAppendKey), T4 (bill requested), T1 (old completed)
create temp table o as select * from "Orders" where "Id"=3;
create temp table onew as
 select * from o limit 0;
insert into onew select * from o; insert into onew select * from o; insert into onew select * from o; insert into onew select * from o;
with n as (select ctid, row_number() over () rn from onew)
update onew set "Id"=100+n.rn, "OrderNumber"=2000+n.rn, "OrderType"=1, "IdempotencyKey"=gen_random_uuid(), "LastAppendKey"=null
 from n where onew.ctid=n.ctid;
update onew set "TableId"=19,"Status"=3,"LastAppendKey"=gen_random_uuid(),"WaiterId"=2 where "Id"=101;   -- active, has append key
update onew set "TableId"=22,"Status"=7,"WaiterId"=2 where "Id"=102;                                  -- bill requested
update onew set "TableId"=19,"Status"=10,"LastAppendKey"=gen_random_uuid(),"ClosedAt"=now()-interval '2 days' where "Id"=103; -- old completed, has append key
update onew set "TableId"=21,"Status"=3 where "Id"=104;                                               -- order on a companion (non-primary) table: unusual legacy shape
insert into "Orders" select * from onew;
update "Tables" set "CurrentOrderId"=101,"Status"=2 where "Id"=19;
update "Tables" set "CurrentOrderId"=102,"Status"=2 where "Id"=22;
-- items with seat codes, a share line, multi-batch
create temp table i as select * from "OrderItems" where "Id"=(select min("Id") from "OrderItems");
create temp table inew as select * from i limit 0;
insert into inew select * from i; insert into inew select * from i; insert into inew select * from i; insert into inew select * from i; insert into inew select * from i;
with n as (select ctid, row_number() over () rn from inew) update inew set "Id"=200+n.rn from n where inew.ctid=n.ctid;
update inew set "OrderId"=101,"SeatCode"='A',"BatchNumber"=1 where "Id"=201;
update inew set "OrderId"=101,"SeatCode"='B',"BatchNumber"=2 where "Id"=202;
update inew set "OrderId"=102,"SeatCode"='01A',"BatchNumber"=1 where "Id"=203;
update inew set "OrderId"=101,"SeatCode"=null,"ItemName"='Equal Share 1/2 (Order #2001)' where "Id"=204;
update inew set "OrderId"=103,"SeatCode"='C',"BatchNumber"=1 where "Id"=205;
insert into "OrderItems" select * from inew;
-- kitchen tickets: completed by the waiter (-> 1), completed by admin handled already (-> 3), open ticket for order 101
create temp table k as select * from "KitchenOrders" where "Id"=1;
create temp table knew as select * from k limit 0; insert into knew select * from k; insert into knew select * from k;
update knew set "Id"=301,"OrderId"=103,"TicketNumber"=9001,"Status"=5,"CompletedBy"=2 where ctid=(select min(ctid) from knew);
update knew set "Id"=302,"OrderId"=101,"TicketNumber"=9002,"Status"=2,"CompletedBy"=null,"CompletedAt"=null where "Id"=1;
insert into "KitchenOrders" select * from knew;
-- bill for the dine-in order on T4 (has table code and seat info)
create temp table b as select * from "Bills" where "Id"=2;
update b set "Id"=100,"BillNumber"=(select max("BillNumber")+1 from "Bills"),"InvoiceNumber"=null,"OrderId"=102,"TableCode"='T4',"Status"=1,"PaymentStatus"=1,"PaidAmount"=0,"FinalizedAt"=null,"SettledAt"=null,"SettledBy"=null,"GrandTotal"=105.00,"Subtotal"=100.00,"TaxAmount"=5.00;
insert into "Bills" select * from b;
-- menu: HSN on items used by existing bill lines; availability mix
update "MenuItems" set "HsnSac"='996331' where "Id" in (select distinct "MenuItemId" from "OrderItems");
update "MenuItems" set "IsAvailable"=false where "Id"=1;                                  -- StockMode 0 and off -> manual
update "MenuItems" set "IsAvailable"=false,"StockMode"=1,"StockRemaining"=0 where "Id"=2;  -- sold out -> not manual
update "MenuItems" set "IsAvailable"=false,"StockMode"=1,"StockRemaining"=7 where "Id"=3;  -- off with stock -> manual
-- cash shifts: closed with variance, handed over without variance, force closed with variance and no reason, closed with null variance
create temp table s as select * from "CashShifts" where "Id"=1;
create temp table snew as select * from s limit 0; insert into snew select * from s; insert into snew select * from s; insert into snew select * from s; insert into snew select * from s;
with n as (select ctid, row_number() over () rn from snew) update snew set "Id"=400+n.rn,"BusinessDay"=("BusinessDay" - n.rn::int),"ClosedAt"=now()-(n.rn||' days')::interval,"ClosedBy"=1 from n where snew.ctid=n.ctid;
update snew set "Status"=3,"ExpectedCash"=1000,"CountedCash"=950,"Variance"=-50,"VarianceReason"='Short, change error',"VarianceApprovedBy"=1 where "Id"=401;
update snew set "Status"=2,"ExpectedCash"=500,"CountedCash"=500,"Variance"=0 where "Id"=402;
update snew set "Status"=4,"ExpectedCash"=700,"CountedCash"=720,"Variance"=20,"VarianceReason"=null,"ForcedReason"='Terminal crashed' where "Id"=403;
update snew set "Status"=3,"Variance"=null where "Id"=404;
insert into "CashShifts" select * from snew;
select setval(pg_get_serial_sequence('"Orders"','Id'), (select max("Id") from "Orders"));
select setval(pg_get_serial_sequence('"OrderItems"','Id'), (select max("Id") from "OrderItems"));
select setval(pg_get_serial_sequence('"KitchenOrders"','Id'), (select max("Id") from "KitchenOrders"));
select setval(pg_get_serial_sequence('"Bills"','Id'), (select max("Id") from "Bills"));
select setval(pg_get_serial_sequence('"CashShifts"','Id'), (select max("Id") from "CashShifts"));
select setval(pg_get_serial_sequence('"Users"','Id'), (select max("Id") from "Users"));
commit;
