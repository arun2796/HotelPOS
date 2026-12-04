begin;
insert into "Reservations" ("Id","TableId","CustomerName","CustomerPhone","PartySize","StartTimeUtc","EndTimeUtc","Status","ChairNumbersCsv","CreatedAt") values
 (501,19,'Seed R1','0000000001',2,'2027-01-10 12:30+00','2027-01-10 14:30+00',1,'1,2',now()),
 (502,19,'Seed R2','0000000002',2,'2027-01-10 13:00+00','2027-01-10 15:00+00',1,'2,3',now()),   -- double books chair 2 -> keeps chair 3 only
 (503,19,'Seed R3','0000000003',4,'2027-01-10 12:30+00','2027-01-10 14:30+00',1,'',now()),       -- names no chairs: wants all 4, only chair 4 is free
 (504,20,'Seed R4','0000000004',5,'2027-01-11 12:30+00','2027-01-11 14:30+00',3,null,now()),     -- cancelled, all 5 chairs (not exclusive)
 (505,20,'Seed R5','0000000005',1,'2027-01-11 12:30+00','2027-01-11 14:30+00',1,'1',now()),      -- same window as cancelled R4: fine
 (506,20,'Seed R6','0000000006',1,'2027-01-12 12:30+00','2027-01-12 14:30+00',2,'5',now()),      -- seated
 (507,19,'Seed R7','0000000007',1,'2027-01-13 12:30+00','2027-01-13 14:30+00',1,'9',now()),      -- names a chair that does not exist -> no row
 (508,19,'Seed R8','0000000008',2,'2027-01-14 12:30+00','2027-01-14 14:30+00',1,' 1, 2 ',now());  -- spaces in the csv
insert into "TableJoins" ("PrimaryTableId","TableIdsCsv","IsActive","JoinedAtUtc","CreatedAt") values
 (19,'20,21',true,'2026-11-20 10:00+00',now()),
 (22,'21',true,'2026-11-20 10:00+00',now());                                                   -- stale: T4 has no companions
commit;
