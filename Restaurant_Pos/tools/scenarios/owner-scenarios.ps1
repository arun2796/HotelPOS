<#
.SYNOPSIS
  Owner restaurant scenarios A–D + drills against a live HotelPOS API on a FRESH demo database, as the real roles.
  Never point it at a venue database: it creates users, a menu item, orders, bills and payments.
.EXAMPLE
  .\tools\scenarios\owner-scenarios.ps1 -BaseUrl http://127.0.0.1:5000 -SeedAdminPassword <Seed:AdminPassword> -UserPassword <any strong password>
#>
param([string]$BaseUrl = 'http://127.0.0.1:5000', [Parameter(Mandatory)][string]$SeedAdminPassword, [Parameter(Mandatory)][string]$UserPassword)
$ErrorActionPreference = 'Continue'
$base = $BaseUrl.TrimEnd('/')
$pw = $UserPassword
$results = New-Object System.Collections.Generic.List[string]
function Check([string]$name, [bool]$cond, [string]$detail = '') { $line = "{0} {1} | {2}" -f ($(if ($cond) { 'PASS' } else { 'FAIL' })), $name, $detail; $results.Add($line); Write-Host $line }
function Login($user, $pass, $device) {
  $r = Invoke-RestMethod -Method Post -Uri "$base/api/auth/login" -ContentType 'application/json' -Body (@{ username = $user; password = $pass; deviceName = $device } | ConvertTo-Json)
  $r.data.accessToken
}
function Api($tok, $method, $path, $body = $null, $key = $null) {
  $h = @{ Authorization = "Bearer $tok" }; if ($key) { $h['Idempotency-Key'] = $key }
  $json = if ($null -ne $body) { $body | ConvertTo-Json -Depth 10 } else { '{}' }
  $sw = [Diagnostics.Stopwatch]::StartNew()
  try {
    $r = if ($method -eq 'Get') { Invoke-WebRequest -UseBasicParsing -Method Get -Uri "$base$path" -Headers $h } else { Invoke-WebRequest -UseBasicParsing -Method $method -Uri "$base$path" -Headers $h -ContentType 'application/json' -Body $json }
    $b = if ($r.Content) { $r.Content | ConvertFrom-Json } else { $null }
    return [pscustomobject]@{ code = [int]$r.StatusCode; data = $b.data; msg = $b.message; ms = $sw.ElapsedMilliseconds }
  } catch {
    $code = 0; $msg = ''
    if ($_.Exception.Response) { $code = [int]$_.Exception.Response.StatusCode; try { $sr = New-Object IO.StreamReader($_.Exception.Response.GetResponseStream()); $t = $sr.ReadToEnd(); $j = $t | ConvertFrom-Json; $msg = "$($j.message) $(@($j.errors) -join ';')" } catch { $msg = $_.Exception.Message } }
    return [pscustomobject]@{ code = $code; data = $null; msg = $msg; ms = $sw.ElapsedMilliseconds }
  }
}
function K { [guid]::NewGuid().ToString() }


# ---- setup on the fresh database: admin password change, role users, a ₹40 + ₹5 parcel item ----
$adminNew = 'Sc#' + [guid]::NewGuid().ToString('N').Substring(0, 12)
$ra = Invoke-RestMethod -Method Post -Uri "$base/api/auth/login" -ContentType 'application/json' -Body (@{ username = 'admin'; password = $SeedAdminPassword; deviceName = 'SC-ADMIN' } | ConvertTo-Json)
if ($ra.data.user.mustChangePassword) { $null = Api $ra.data.accessToken Post '/api/auth/change-password' @{ currentPassword = $SeedAdminPassword; newPassword = $adminNew }; $AD = Login 'admin' $adminNew 'SC-ADMIN' } else { $AD = $ra.data.accessToken }
foreach ($u in @(@{n='pxwaiter';r='Waiter'}, @{n='pxwaiter2';r='Waiter'}, @{n='pxkitchen';r='Kitchen'}, @{n='pxcashier';r='Cashier'}, @{n='pxmanager';r='Manager'})) { $null = Api $AD Post '/api/users' @{ username=$u.n; displayName=$u.n; password=$pw; roles=@($u.r); mustChangePassword=$false } }
$m0 = (Api $AD Get '/api/menu').data; $ref = $m0.items | Where-Object { @($_.modifierGroupIds).Count -eq 0 } | Select-Object -First 1
$pi = Api $AD Post '/api/menu-items' @{ categoryId=$ref.categoryId; name='PX Idli'; price=40; taxId=$ref.taxId; preparationStationId=$ref.stationId; packagingCharge=5; requiresPreparation=$true; isAvailable=$true }
Check 'setup: users and PX Idli (₹40, packing ₹5)' ($pi.code -in 200,201) "item=$($pi.data.id) $($pi.msg)"
$idliId = $pi.data.id
$W = Login 'pxwaiter' $pw 'PX-WAITER'; $KT = Login 'pxkitchen' $pw 'PX-KITCHEN'; $C = Login 'pxcashier' $pw 'PX-CASHIER'; $M = Login 'pxmanager' $pw 'PX-MANAGER'
Check 'login waiter/kitchen/cashier/manager' ([bool]($W -and $KT -and $C -and $M))

$menu = (Api $W Get '/api/menu').data
$required = @($menu.modifierGroups | Where-Object { $_.minSelections -gt 0 } | ForEach-Object { $_.id })
$items = @($menu.items | Where-Object { $_.isAvailable -and @($_.portions).Count -le 1 -and -not (@($_.modifierGroupIds) | Where-Object { $required -contains $_ }) })
Check 'menu has plain items' ($items.Count -ge 3) "usable=$($items.Count)"
$i1 = $items[0]; $i2 = $items[1]; $i3 = $items[2]
function L($it, $q, $extra = @{}) { $l = @{ menuItemId = $it.id; quantity = $q }; $p = @($it.portions); if ($p.Count -gt 0) { $l.portionId = $p[0].id }; foreach ($k in $extra.Keys) { $l[$k] = $extra[$k] }; $l }
function Tbl($code) { @((Api $W Get '/api/tables').data.sections.tables) | Where-Object { $_.code -eq $code } | Select-Object -First 1 }
function Ch($code, $n) { @((Tbl $code).chairs) | Where-Object { $_.number -eq $n } | Select-Object -First 1 }
function Kitchen($order, $how) {
  foreach ($t in @($order.tickets | Where-Object { $_.status -notin 'Completed','Cancelled' })) {
    $a = Api $KT Post "/api/kitchen/orders/$($t.id)/start"; $b = Api $KT Post "/api/kitchen/orders/$($t.id)/ready"
    $c = if ($how -eq 'serve') { Api $KT Post "/api/kitchen/orders/$($t.id)/serve" } else { Api $W Post "/api/kitchen/orders/$($t.id)/pickup" }
    "$($t.id):$($a.code)/$($b.code)/$($c.code)"
  }
}

# ---- cash shift (cashier) ----
$den = @((Api $C Get '/api/denominations').data)
$shift = (Api $C Get '/api/shifts/current').data
if (-not $shift) { $o = Api $C Post '/api/shifts' @{ counts = @(@{ denominationId = ($den | Where-Object { [decimal]$_.value -eq 500 } | Select-Object -First 1).id; quantity = 4 }) }; $shift = $o.data; Check 'shift opened (float 2000)' ($o.code -in 200,201) "code=$($o.code) $($o.msg)" }

# ---- Scenario A: T01 four chairs, independent groups ----
$tA = Tbl 'T03'
Check 'A0 T03 has 4 free chairs' (@($tA.chairs | Where-Object status -eq 'Free').Count -eq 4) "chairs=$((@($tA.chairs) | ForEach-Object { "$($_.number):$($_.status)" }) -join ' ')"
$kA = K
$r = Api $W Post '/api/orders' @{ orderType = 'DineIn'; tableId = $tA.id; guestCount = 2; chairNumbers = @(1,2); submit = $true; items = @((L $i1 4), (L $i2 2)) } $kA
$oA = $r.data
Check 'A1 Bill A on chairs 1,2 sent to kitchen' ($r.code -in 200,201 -and $oA.id -gt 0) "order #$($oA.orderNumber) letter=$($oA.billLetter) tickets=$(@($oA.tickets).Count) $($r.ms) ms $($r.msg)"
$rr = Api $W Post '/api/orders' @{ orderType = 'DineIn'; tableId = $tA.id; guestCount = 2; chairNumbers = @(1,2); submit = $true; items = @((L $i1 4), (L $i2 2)) } $kA
Check 'DRILL lost response / double tap: same key -> same order' ($rr.code -in 200,201 -and $rr.data.id -eq $oA.id) "replay code=$($rr.code) id=$($rr.data.id)"
$r = Api $W Post '/api/orders' @{ orderType = 'DineIn'; tableId = $tA.id; guestCount = 1; chairNumbers = @(3); submit = $true; items = @((L $i3 1)) } (K)
$oB = $r.data
Check 'A2 Bill B on chair 3 is a separate order' ($r.code -in 200,201 -and $oB.id -gt 0 -and $oB.id -ne $oA.id) "order #$($oB.orderNumber) letter=$($oB.billLetter) $($r.msg)"
$r = Api $W Post '/api/orders' @{ orderType = 'DineIn'; tableId = $tA.id; guestCount = 1; chairNumbers = @(4); submit = $true; items = @((L $i3 1)) } (K)
$oC = $r.data
Check 'A3 Bill C on chair 4' ($r.code -in 200,201 -and $oC.id -gt 0) "order #$($oC.orderNumber) letter=$($oC.billLetter) $($r.msg)"
$r = Api $W Post '/api/orders' @{ orderType = 'DineIn'; tableId = $tA.id; guestCount = 1; chairNumbers = @(1); submit = $true; items = @((L $i3 1)) } (K)
Check 'A4 occupied chair 1 refused for another customer' ($r.code -eq 409) "code=$($r.code) $($r.msg)"
$before = @($oA.tickets).Count
$r = Api $W Post "/api/orders/$($oA.id)/items" @{ items = @((L $i2 2)) } (K)
$oA2 = $r.data
$newest = @($oA2.tickets) | Sort-Object id | Select-Object -Last 1
$newKot = (Api $KT Get "/api/kitchen/orders/$($newest.id)").data; $newQty = [int](@($newKot.items) | Measure-Object -Property quantity -Sum).Sum
$newNames = (@($newKot.items) | ForEach-Object { "$($_.quantity)x$($_.name)" }) -join ','
Check 'A5 Continue Order: same order, new KOT with only the 2 extra' ($r.code -in 200,201 -and $oA2.id -eq $oA.id -and @($oA2.tickets).Count -eq ($before + 1) -and $newQty -eq 2) "tickets $before->$(@($oA2.tickets).Count) newKOT=$newNames $($r.ms) ms"
$tk = @($oA2.tickets) | Sort-Object id
$st = Api $KT Post "/api/kitchen/orders/$($tk[0].id)/start"
$tkAfter = (Api $KT Get "/api/kitchen/orders/$($tk[0].id)").data
Check 'A6 kitchen Accept -> Preparing' ($st.code -eq 200 -and $tkAfter.status -in 'Preparing','Accepted') "status=$($tkAfter.status) $($st.ms) ms"
$rd = Api $KT Post "/api/kitchen/orders/$($tk[0].id)/ready"
$sv = Api $KT Post "/api/kitchen/orders/$($tk[0].id)/serve"
[void](Api $KT Post "/api/kitchen/orders/$($tk[1].id)/start"); [void](Api $KT Post "/api/kitchen/orders/$($tk[1].id)/ready")
$pk = Api $W Post "/api/kitchen/orders/$($tk[1].id)/pickup"
$dup = Api $KT Post "/api/kitchen/orders/$($tk[1].id)/serve"
$t1d = (Api $KT Get "/api/kitchen/orders/$($tk[1].id)").data
Check 'A7 ticket 1 Served by kitchen, ticket 2 picked up by waiter' ($rd.code -eq 200 -and $sv.code -eq 200 -and $pk.code -eq 200) "ready=$($rd.code) serve=$($sv.code) pickup=$($pk.code)"
Check 'A8 late kitchen Served on a picked-up ticket changes nothing' ($t1d.status -eq 'Completed' -and "$($t1d.pickupKind)" -notmatch 'KitchenServed') "dupServe=$($dup.code) kind=$($t1d.pickupKind)"
$rb = Api $W Post "/api/orders/$($oA.id)/request-bill" $null (K)
$bill = $rb.data
$ordNow = (Api $W Get "/api/orders/$($oA.id)").data
Check 'A9 one bill for Bill A incl. the additional KOT' ($rb.code -in 200,201 -and [decimal]$bill.grandTotal -gt 0 -and $bill.status -ne $null) "bill=$($bill.billNumber) grandTotal=$($bill.grandTotal) orderApproxSubtotal=$($ordNow.approxSubtotal) $($rb.msg)"
$cl = Api $C Post "/api/billing/$($bill.id)/claim" @{ override = $false }
$methods = @((Api $C Get '/api/payment-methods').data)
$cash = $methods | Where-Object { $_.name -match '^cash' } | Select-Object -First 1
$upi = $methods | Where-Object { $_.name -match 'upi' } | Select-Object -First 1
$total = [decimal]$cl.data.grandTotal; $upiAmt = [math]::Round($total / 2, 2)
$pkey = K
$p1 = Api $C Post "/api/billing/$($bill.id)/payments" @{ paymentMethodId = $upi.id; amount = $upiAmt; reference = 'UPI-PX-001'; rowVersion = $cl.data.rowVersion } $pkey
$p1b = Api $C Post "/api/billing/$($bill.id)/payments" @{ paymentMethodId = $upi.id; amount = $upiAmt; reference = 'UPI-PX-001'; rowVersion = $cl.data.rowVersion } $pkey
$b1 = (Api $C Get "/api/billing/$($bill.id)").data
Check 'DRILL payment double-press: same key -> one payment' (@($b1.payments).Count -eq 1 -and $p1.code -eq 200) "payments=$(@($b1.payments).Count) codes=$($p1.code)/$($p1b.code) $($p1.msg)"
$due = [decimal]$b1.balanceDue
$tender = [math]::Ceiling($due / 100) * 100
$p2 = Api $C Post "/api/billing/$($bill.id)/payments" @{ paymentMethodId = $cash.id; amount = $due; tendered = $tender; rowVersion = $b1.rowVersion } (K)
$b2 = (Api $C Get "/api/billing/$($bill.id)").data
Check 'A10 UPI + cash settle Bill A exactly' ($p2.code -in 200,201 -and [decimal]$b2.balanceDue -eq 0) "total=$total upi=$upiAmt cash=$due tendered=$tender change=$($tender-$due) status=$($b2.status) $($p2.ms) ms $($p2.msg)"
$c12 = @((Tbl 'T03').chairs | Where-Object { $_.number -in 1,2 })
Check 'A11 paid guests stay seated until Departed' (@($c12 | Where-Object status -eq 'Free').Count -eq 0) "chairs1-2=$(($c12 | ForEach-Object status) -join ',')"
$dp = Api $W Post "/api/orders/$($oA.id)/departed"
$after = @((Tbl 'T03').chairs)
$c3 = $after | Where-Object number -eq 3; $c4 = $after | Where-Object number -eq 4
Check 'A12 Departed frees only chairs 1-2; Bills B and C keep chairs 3 and 4' ($dp.code -eq 200 -and $c3.status -eq 'Occupied' -and $c4.status -eq 'Occupied' -and @($after | Where-Object { $_.number -in 1,2 -and $_.status -eq 'Occupied' }).Count -eq 0) "$(($after | ForEach-Object { "$($_.number):$($_.status)$($_.billLetter)" }) -join ' ')"
$oBnow = (Api $W Get "/api/orders/$($oB.id)").data
Check 'A13 Bill B unaffected' ($oBnow.status -notin 'Paid','Closed','Cancelled' -and @($oBnow.items).Count -ge 1) "B status=$($oBnow.status)"

# ---- Scenario B: T02 (4) + T11 (6) joined for 10 guests ----
$t02 = Tbl 'T04'; $t11 = Tbl 'T12'
$j = Api $W Post '/api/tables/join' @{ primaryTableId = $t02.id; tableIds = @($t02.id, $t11.id) }
Check 'B1 join T04(4) + T12(6)' ($j.code -eq 200) "code=$($j.code) $($j.msg)"
$t11j = Tbl 'T12'; $t02j = Tbl 'T04'
Check 'B2 both physical tables still listed, marked joined' ($t11j -and $t02j -and $t11j.isJoined -and $t02j.isJoined) "T02 joined=$($t02j.isJoined) T11 joined=$($t11j.isJoined) group=$($t02j.groupTableCodes -join '+')"
$r = Api $W Post '/api/orders' @{ orderType = 'DineIn'; tableId = $t02.id; guestCount = 10; submit = $true; items = @((L $i1 10)) } (K)
$oG = $r.data
Check 'B3 one order for 10 guests' ($r.code -in 200,201 -and $oG.id -gt 0) "order #$($oG.orderNumber) $($r.msg)"
$t11o = Tbl 'T12'
Check 'B4 opening T11 leads to the same order' ($t11o.currentOrderId -eq $oG.id -or $t11o.groupOrderNumber -eq $oG.orderNumber) "T11 currentOrderId=$($t11o.currentOrderId) groupOrder=$($t11o.groupOrderNumber)"
$r = Api $W Post "/api/orders/$($oG.id)/items" @{ items = @((L $i2 4 @{ servingTableId = $t11.id })) } (K)
Check 'B5 extra items for T11 go on the same order' ($r.code -in 200,201 -and $r.data.id -eq $oG.id) "tickets=$(@($r.data.tickets).Count) $($r.msg)"
$oGk = $r.data; [void](Kitchen $oGk 'pickup')
$rb = Api $W Post "/api/orders/$($oG.id)/request-bill" $null (K)
$gNow = (Api $W Get "/api/orders/$($oG.id)").data
Check 'B6 one combined bill' ($rb.code -in 200,201 -and [decimal]$rb.data.grandTotal -gt 0) "grandTotal=$($rb.data.grandTotal) items=$(@($gNow.items).Count) $($rb.msg)"
$cg = Api $C Post "/api/billing/$($rb.data.id)/claim" @{ override = $false }
$pg = Api $C Post "/api/billing/$($rb.data.id)/payments" @{ paymentMethodId = $cash.id; amount = [decimal]$cg.data.grandTotal; tendered = [decimal]$cg.data.grandTotal; rowVersion = $cg.data.rowVersion } (K)
Check 'B7 group paid' ($pg.code -in 200,201) "$($pg.msg)"
$dg = Api $W Post "/api/orders/$($oG.id)/departed"
$free11 = @((Tbl 'T12').chairs | Where-Object { $_.status -eq 'Occupied' }).Count; $free02 = @((Tbl 'T04').chairs | Where-Object { $_.status -eq 'Occupied' }).Count
Check 'B8 departure releases all 10 chairs' ($dg.code -eq 200 -and $free11 -eq 0 -and $free02 -eq 0) "occupied left T02=$free02 T11=$free11 $($dg.msg)"


# ---- Scenario C: cashier takeaway with parcel (owner rule 4 x 40 + 5 = 165) and drawer reconciliation ----
$r = Api $C Post '/api/orders' @{ orderType = 'Takeaway'; guestCount = 1; customerName = 'PX walk-in'; submit = $true; items = @(@{ menuItemId = $idliId; quantity = 4; isParcel = $true }) } (K)
$ln = @($r.data.items)[0]
Check 'C1 parcel line = 4 x 40 + 5 once = 165' ($r.code -in 200,201 -and [decimal]$ln.lineTotal -eq 165) "code=$($r.code) unit=$($ln.unitPrice) packing=$($ln.packagingCharge) perLine=$($ln.packagingPerLine) line=$($ln.lineTotal)"
$rbT = Api $C Post "/api/orders/$($r.data.id)/request-bill" $null (K)
$bT = (Api $C Get "/api/billing/$($rbT.data.id)").data
Check 'C2 parcel bill: food 160 + parcel 5 = subtotal 165 before GST' ([decimal]$bT.foodSubtotal -eq 160 -and [decimal]$bT.parcelCharges -eq 5 -and [decimal]$bT.subtotal -eq 165) "food=$($bT.foodSubtotal) parcel=$($bT.parcelCharges) subtotal=$($bT.subtotal) tax=$($bT.taxAmount) total=$($bT.grandTotal)"
$x = (Api $C Get "/api/shifts/$($shift.id)/x-report").data
Check 'C3 X-report: UPI kept out of drawer cash' ($null -ne $x -and [decimal]$x.shift.upiCollections -gt 0 -and [decimal]$x.shift.expectedCash -eq ([decimal]$x.shift.floatAmount + [decimal]$x.shift.netCash)) "float=$($x.shift.floatAmount) cash=$($x.shift.cashCollections) upi=$($x.shift.upiCollections) expectedDrawer=$($x.shift.expectedCash)"

# ---- Scenario D: cashier combines bills of two DIFFERENT waiters (owner decision 2026-12-05) ----
$W2 = Login 'pxwaiter2' $pw 'PX-WAITER2'
$t05 = Tbl 'T05'; $t06 = Tbl 'T06'
$r1 = Api $W Post '/api/orders' @{ orderType = 'DineIn'; tableId = $t05.id; guestCount = 2; chairNumbers = @(1,2); submit = $true; items = @((L $i1 2)) } (K)
$r2 = Api $W2 Post '/api/orders' @{ orderType = 'DineIn'; tableId = $t06.id; guestCount = 3; chairNumbers = @(1,2,3); submit = $true; items = @((L $i2 3)) } (K)
Check 'D1 waiter1 order on T05, waiter2 order on T06' ($r1.code -in 200,201 -and $r2.code -in 200,201) "#$($r1.data.orderNumber) / #$($r2.data.orderNumber)"
[void](Kitchen $r1.data 'pickup')
$t2 = @($r2.data.tickets)[0]; [void](Api $KT Post "/api/kitchen/orders/$($t2.id)/start"); [void](Api $KT Post "/api/kitchen/orders/$($t2.id)/ready")
$b1 = Api $W Post "/api/orders/$($r1.data.id)/request-bill" $null (K); $b2 = Api $W2 Post "/api/orders/$($r2.data.id)/request-bill" $null (K)
Check 'D2 both bills requested (waiter2 food Ready, not yet picked up)' ($b1.code -in 200,201 -and $b2.code -in 200,201) "$($b1.msg) / $($b2.msg)"
$sum = [decimal]$b1.data.grandTotal + [decimal]$b2.data.grandTotal
$cb = Api $C Post '/api/billing/combine' @{ billIds = @($b1.data.id, $b2.data.id) }
Check 'D3 cashier combines the two waiters bills' ($cb.code -in 200,201 -and $cb.data.id -gt 0) "code=$($cb.code) total=$($cb.data.grandTotal) (separate bills summed $sum) $($cb.msg)"
Check 'D4 combined total equals the two bills (within rounding)' ([math]::Abs([decimal]$cb.data.grandTotal - $sum) -le 1) "combined=$($cb.data.grandTotal) sum=$sum"
$pk = Api $W2 Post "/api/kitchen/orders/$($t2.id)/pickup"
Check 'D5 waiter2 can still pick up their Ready food after the combine' ($pk.code -eq 200) "code=$($pk.code) $($pk.msg)"
$tk2 = (Api $KT Get "/api/kitchen/orders/$($t2.id)").data
Check 'D6 the moved ticket keeps its table (food goes to T06)' ("$($tk2.tableCode)$($tk2.tableName)" -match 'T06') "ticket table=$($tk2.tableCode) status=$($tk2.status)"
$my2 = (Api $W2 Get '/api/tables/my').data
Check 'D7 waiter2 My Tables still shows T06' ((($my2 | ConvertTo-Json -Depth 8) -match '"T06"')) "myTables(w2) contains T06"
$cl = Api $C Post "/api/billing/$($cb.data.id)/claim" @{ override = $false }
$pd = Api $C Post "/api/billing/$($cb.data.id)/payments" @{ paymentMethodId = $cash.id; amount = [decimal]$cl.data.grandTotal; tendered = [decimal]$cl.data.grandTotal; rowVersion = $cl.data.rowVersion } (K)
Check 'D8 combined bill paid' ($pd.code -in 200,201) "$($pd.msg)"
$target = $cb.data.orderId
$dp = Api $C Post "/api/orders/$target/departed"
if ($dp.code -ne 200) { $dp = Api $M Post "/api/orders/$target/departed" }
$occ5 = @((Tbl 'T05').chairs | Where-Object status -eq 'Occupied').Count; $occ6 = @((Tbl 'T06').chairs | Where-Object status -eq 'Occupied').Count
Check 'D9 departure frees the chairs on BOTH tables' ($dp.code -eq 200 -and $occ5 -eq 0 -and $occ6 -eq 0) "departed=$($dp.code) occupied T05=$occ5 T06=$occ6 $($dp.msg)"

"`n=== SUMMARY ==="; $results | ForEach-Object { $_ }
"PASS: $(@($results | Where-Object { $_ -like 'PASS*' }).Count)  FAIL: $(@($results | Where-Object { $_ -like 'FAIL*' }).Count)"
