<#
.SYNOPSIS
  A full busy restaurant day (opening, breakfast, lunch rush, evening, closing) against a live HotelPOS API on a FRESH
  demo database, as the real roles, with concurrency drills and an end-of-day financial reconciliation.
  Never point it at a venue database: it creates 28 tables, 200+ menu items, users, orders, bills, payments and
  (with -RunDayEnd) closes the business day.
.EXAMPLE
  .\tools\scenarios\busy-day.ps1 -BaseUrl http://127.0.0.1:5101 -SeedAdminPassword <Seed:AdminPassword> -UserPassword <strong password> -RunDayEnd
#>
param(
  [string]$BaseUrl = 'http://127.0.0.1:5000',
  [Parameter(Mandatory)][string]$SeedAdminPassword,
  [Parameter(Mandatory)][string]$UserPassword,
  [string]$AdminPassword = 'BusyDay#Admin2026',
  [switch]$RunDayEnd,
  [int]$VolumeOrders = 40,
  [string]$OutFile
)
$ErrorActionPreference = 'Continue'
[Net.ServicePointManager]::DefaultConnectionLimit = 64
[Net.WebRequest]::DefaultWebProxy = $null
$base = $BaseUrl.TrimEnd('/')
$pw = $UserPassword
$run = Get-Date -Format 'yyyyMMdd-HHmm'
if (-not $OutFile) { $OutFile = Join-Path $PSScriptRoot "..\..\.chatgpt\product-completion\evidence\busy-day-$run.txt" }
$results = New-Object System.Collections.Generic.List[string]
$lat = @{}
function Rec([string]$op, [double]$ms) { if (-not $op) { return }; if (-not $lat.ContainsKey($op)) { $lat[$op] = New-Object System.Collections.Generic.List[double] }; $lat[$op].Add($ms) }
function Check([string]$name, [bool]$cond, [string]$detail = '') { $line = "{0} {1} | {2}" -f ($(if ($cond) { 'PASS' } else { 'FAIL' })), $name, $detail; $results.Add($line); Write-Host $line }
function Note([string]$text) { $results.Add("NOTE $text"); Write-Host "NOTE $text" }
function Phase([string]$name) { $results.Add(''); $results.Add("=== $name ==="); Write-Host "`n=== $name ===" }
function K { [guid]::NewGuid().ToString() }

$ApiCore = {
  param($base, $tok, $method, $path, $json, $key, $startAt)
  [Net.ServicePointManager]::DefaultConnectionLimit = 64
  [Net.WebRequest]::DefaultWebProxy = $null
  if ($startAt) { while ([DateTime]::UtcNow.Ticks -lt $startAt) { } }
  $h = @{ Authorization = "Bearer $tok" }; if ($key) { $h['Idempotency-Key'] = $key }
  $sw = [Diagnostics.Stopwatch]::StartNew()
  try {
    $r = if ($method -eq 'Get') { Invoke-WebRequest -UseBasicParsing -Method Get -Uri "$base$path" -Headers $h } else { Invoke-WebRequest -UseBasicParsing -Method $method -Uri "$base$path" -Headers $h -ContentType 'application/json; charset=utf-8' -Body ([Text.Encoding]::UTF8.GetBytes($json)) }
    $b = if ($r.Content) { $r.Content | ConvertFrom-Json } else { $null }
    return [pscustomobject]@{ code = [int]$r.StatusCode; data = $b.data; msg = $b.message; ms = $sw.ElapsedMilliseconds; err = $null }
  } catch {
    $code = 0; $msg = ''; $errCode = $null
    if ($_.Exception.Response) {
      $code = [int]$_.Exception.Response.StatusCode
      try { $sr = New-Object IO.StreamReader($_.Exception.Response.GetResponseStream()); $t = $sr.ReadToEnd(); $j = $t | ConvertFrom-Json; $msg = "$($j.message) $(@($j.errors) -join ';')"; $errCode = $j.errorCode; if (-not $errCode) { $errCode = $j.code } } catch { $msg = $_.Exception.Message }
    } else { $msg = $_.Exception.Message }
    return [pscustomobject]@{ code = $code; data = $null; msg = $msg.Trim(); ms = $sw.ElapsedMilliseconds; err = $errCode }
  }
}
function Api($tok, $method, $path, $body = $null, $key = $null, $op = $null) {
  $json = if ($null -ne $body) { $body | ConvertTo-Json -Depth 12 } else { '{}' }
  $r = & $ApiCore $base $tok $method $path $json $key $null
  Rec $op $r.ms
  $r
}
# Several requests released at the same instant from separate runspaces (real concurrency, not sequential calls).
function Par([object[]]$specs) {
  $pool = [runspacefactory]::CreateRunspacePool(1, [Math]::Max(2, $specs.Count)); $pool.Open()
  $startAt = [DateTime]::UtcNow.AddMilliseconds(1500).Ticks
  $jobs = foreach ($s in $specs) {
    $json = if ($null -ne $s.body) { $s.body | ConvertTo-Json -Depth 12 } else { '{}' }
    $ps = [powershell]::Create(); $ps.RunspacePool = $pool
    [void]$ps.AddScript($ApiCore).AddArgument($base).AddArgument($s.tok).AddArgument($s.method).AddArgument($s.path).AddArgument($json).AddArgument($s.key).AddArgument($startAt)
    [pscustomobject]@{ ps = $ps; h = $ps.BeginInvoke(); op = $s.op }
  }
  $out = foreach ($j in $jobs) { $r = $j.ps.EndInvoke($j.h); $j.ps.Dispose(); $x = @($r)[0]; Rec $j.op $x.ms; $x }
  $pool.Close(); $pool.Dispose()
  , @($out)
}
function Login($user, $pass, $device = $null) {
  $b = @{ username = $user; password = $pass }; if ($device) { $b.deviceName = $device; $b.deviceType = 'Billing' }
  # The server allows 10 sign-ins per IP per minute. Every phone has its own IP on a real LAN; this script signs everyone in from one
  # host, so it waits out Retry-After instead of loosening the limit.
  for ($try = 0; $try -lt 4; $try++) {
    $sw = [Diagnostics.Stopwatch]::StartNew()
    try {
      $r = Invoke-RestMethod -Method Post -Uri "$base/api/auth/login" -ContentType 'application/json' -Body ($b | ConvertTo-Json)
      Rec 'login' $sw.ElapsedMilliseconds
      return $r.data.accessToken
    } catch {
      $resp = $_.Exception.Response
      if ($resp -and [int]$resp.StatusCode -eq 429) { $wait = 1 + [int]("0" + $resp.Headers['Retry-After']); $script:loginWaits += $wait; Start-Sleep -Seconds $wait } else { Note "login $user failed: $($_.Exception.Message)"; return $null }
    }
  }
  $null
}
$script:loginWaits = 0
function Ok($r) { $r.code -in 200, 201 }

# ======================================================================= SETUP ==========================================
Phase 'SETUP (28 tables, 4 stations, 200+ items, 11 staff)'
$AD = $null
try {
  $ra = Invoke-RestMethod -Method Post -Uri "$base/api/auth/login" -ContentType 'application/json' -Body (@{ username = 'admin'; password = $SeedAdminPassword; deviceName = 'BD-ADMIN' } | ConvertTo-Json)
  if ($ra.data.user.mustChangePassword) { $null = Api $ra.data.accessToken Post '/api/auth/change-password' @{ currentPassword = $SeedAdminPassword; newPassword = $AdminPassword } } else { $AD = $ra.data.accessToken }
} catch { }
if (-not $AD) { $AD = Login 'admin' $AdminPassword 'BD-ADMIN' }
Check 'admin signed in' ([bool]$AD)

$taxes = @((Api $AD Get '/api/taxes').data); $gst5 = ($taxes | Where-Object { [decimal]$_.ratePercent -eq 5 } | Select-Object -First 1).id; $gst18 = ($taxes | Where-Object { [decimal]$_.ratePercent -eq 18 } | Select-Object -First 1).id
$stations = @((Api $AD Get '/api/stations').data)
if (-not ($stations | Where-Object code -eq 'TIFF')) { $null = Api $AD Post '/api/stations' @{ name = 'Tiffin & Dosa'; code = 'TIFF'; sortOrder = 4; isActive = $true }; $stations = @((Api $AD Get '/api/stations').data) }
$stMain = ($stations | Where-Object code -eq 'MAIN').id; $stBar = ($stations | Where-Object code -eq 'BAR').id; $stLive = ($stations | Where-Object code -eq 'LIVE').id; $stTiff = ($stations | Where-Object code -eq 'TIFF').id
Check 'four kitchen stations' ($stations.Count -ge 4 -and $stTiff) "stations=$(($stations | ForEach-Object code) -join ',')"

# Floor: top up to 28 tables with 2-, 6- and 8-seat tables in a new Rooftop section.
$sections = @((Api $AD Get '/api/sections').data)
$roof = $sections | Where-Object name -eq 'Rooftop'
if (-not $roof) { $roof = (Api $AD Post '/api/sections' @{ name = 'Rooftop'; sortOrder = 9 }).data }
$existing = @((Api $AD Get '/api/tables').data.sections.tables)
$newTables = @(@{c='R01';n=2}, @{c='R02';n=2}, @{c='R03';n=6}, @{c='R04';n=6}, @{c='R05';n=8}, @{c='R06';n=8}, @{c='R07';n=2}, @{c='R08';n=4})
foreach ($t in $newTables) { if (@($existing).Count -ge 28) { break }; if (-not ($existing | Where-Object code -eq $t.c)) { $x = Api $AD Post '/api/tables' @{ code = $t.c; sectionId = $roof.id; capacity = $t.n }; $existing = @((Api $AD Get '/api/tables').data.sections.tables) } }
$caps = ($existing | Group-Object capacity | Sort-Object { [int]$_.Name } | ForEach-Object { "$($_.Name)-seat x$($_.Count)" }) -join ', '
Check 'floor has 28 tables of mixed sizes' (@($existing).Count -ge 28) "tables=$(@($existing).Count) [$caps]"

# Menu: 10 categories x ~20 items generated, plus the scenario items.
$cats = @((Api $AD Get '/api/categories').data)
$plan = [ordered]@{
  'Tiffin'   = @{ st = $stTiff; base = @('Idli','Mini Idli','Medu Vada','Sambar Vada','Rasam Vada','Pongal','Ghee Pongal','Upma','Rava Upma','Poori','Chapathi','Idiyappam','Appam','Kal Dosa','Plain Uthappam','Onion Uthappam','Tomato Uthappam','Rava Kichadi','Kuzhi Paniyaram','Adai Avial') }
  'Dosa'     = @{ st = $stTiff; base = @('Plain Dosa','Masala Dosa','Ghee Roast','Onion Dosa','Rava Dosa','Rava Masala Dosa','Paneer Dosa','Set Dosa','Podi Dosa','Cheese Dosa','Mushroom Dosa','Egg Dosa','Chicken Kheema Dosa','Mysore Masala Dosa','Paper Roast','Butter Dosa','Pesarattu','Neer Dosa','Wheat Dosa','Ragi Dosa') }
  'Meals'    = @{ st = $stMain; base = @('South Indian Meals','Special Meals','Mini Meals','Curd Rice','Sambar Rice','Lemon Rice','Tamarind Rice','Tomato Rice','Coconut Rice','Jeera Rice','Ghee Rice','Veg Pulao','Steamed Rice','Bisi Bele Bath','Rasam Rice','Kara Kuzhambu Rice','Vathal Kuzhambu Rice','Mor Kuzhambu Rice','Pudina Rice','Kalkandu Pongal') }
  'Curries'  = @{ st = $stMain; base = @('Dal Tadka','Dal Fry','Paneer Butter Masala','Kadai Paneer','Palak Paneer','Chana Masala','Veg Kurma','Aloo Gobi','Mushroom Masala','Chicken Chettinad','Butter Chicken','Pepper Chicken','Mutton Curry','Mutton Chukka','Fish Curry','Prawn Masala','Egg Curry','Egg Masala','Kadai Chicken','Chicken Kurma') }
  'Chinese'  = @{ st = $stLive; base = @('Veg Fried Rice','Egg Fried Rice','Chicken Fried Rice','Schezwan Fried Rice','Veg Noodles','Egg Noodles','Chicken Noodles','Gobi Manchurian','Paneer Chilli','Chilli Chicken','Chicken 65','Mushroom Pepper Fry','Baby Corn Manchurian','Veg Manchow Soup','Chicken Manchow Soup','Hot and Sour Soup','Sweet Corn Soup','Dragon Chicken','Honey Chilli Potato','Crispy Veg') }
  'Tandoor'  = @{ st = $stLive; base = @('Tandoori Chicken','Chicken Tikka','Malai Tikka','Paneer Tikka','Fish Tikka','Tangdi Kebab','Seekh Kebab','Hariyali Kebab','Reshmi Kebab','Tandoori Roti','Butter Roti','Plain Naan','Butter Naan','Garlic Naan','Cheese Naan','Kulcha','Lachha Paratha','Pudina Paratha','Rumali Roti','Tandoori Mushroom') }
  'Biryani2' = @{ st = $stMain; base = @('Veg Dum Biryani','Paneer Biryani','Mushroom Biryani','Egg Dum Biryani','Chicken Dum Biryani','Chicken 65 Biryani','Mutton Dum Biryani','Prawn Biryani','Fish Biryani','Kuska','Thalapakatti Chicken','Ambur Chicken Biryani','Hyderabadi Chicken','Donne Biryani','Chicken Fry Piece Biryani','Boneless Chicken Biryani','Mutton Keema Biryani','Family Pack Chicken','Family Pack Mutton','Biryani Rice Only') }
  'Juices'   = @{ st = $stBar; base = @('Fresh Lime Water','Fresh Lime Soda','Watermelon Juice','Orange Juice','Pineapple Juice','Mosambi Juice','Grape Juice','Pomegranate Juice','Mango Juice','Apple Juice','Banana Milkshake','Chocolate Milkshake','Strawberry Milkshake','Vanilla Milkshake','Badam Milk','Rose Milk','Lassi','Sweet Lassi','Butter Milk','Nannari Sarbath') }
  'Hot Drinks'= @{ st = $stBar; base = @('Filter Coffee','Tea','Masala Tea','Ginger Tea','Green Tea','Lemon Tea','Black Coffee','Cappuccino','Boost','Horlicks','Hot Chocolate','Sukku Malli Coffee','Milk','Badam Tea','Elaichi Tea','Cardamom Coffee','Bru Coffee','Kashaya','Turmeric Milk','Hot Water') }
  'Sweets'   = @{ st = $stMain; base = @('Gulab Jamun','Rasmalai','Kesari','Payasam','Carrot Halwa','Ice Cream Vanilla','Ice Cream Chocolate','Fruit Salad','Kulfi','Badam Halwa','Mysore Pak','Jangiri','Laddu','Rasgulla','Brownie with Ice Cream','Falooda','Pista Kulfi','Bread Halwa','Elaneer Payasam','Semiya Payasam') }
}
$m0 = (Api $AD Get '/api/menu').data
$have = @{}; foreach ($i in @($m0.items)) { if ($i.code) { $have[$i.code] = $i.id } }
$ci = 0; $created = 0; $createFails = 0
foreach ($cname in $plan.Keys) {
  $ci++
  $cat = $cats | Where-Object name -eq $cname
  if (-not $cat) { $cat = (Api $AD Post '/api/categories' @{ name = $cname; sortOrder = 10 + $ci }).data }
  $n = 0
  foreach ($name in $plan[$cname].base) {
    $n++; $code = 'B{0:00}{1:00}' -f $ci, $n
    if ($have.ContainsKey($code)) { continue }
    $price = 30 + (($ci * 37 + $n * 13) % 27) * 10
    $body = @{ categoryId = $cat.id; name = $name; code = $code; price = $price; taxId = $(if ($cname -in 'Juices') { $gst18 } else { $gst5 }); preparationStationId = $plan[$cname].st; sortOrder = $n; isAvailable = $true; requiresPreparation = $true; packagingCharge = $(if ($n % 4 -eq 0) { 10 } elseif ($n % 3 -eq 0) { 5 } else { 0 }) }
    if ($n % 5 -eq 0) { $body.portions = @(@{ name = 'Half'; price = [math]::Round($price * 0.6); isDefault = $false; sortOrder = 1; stockUnitsPerPortion = 0.5 }, @{ name = 'Full'; price = $price; isDefault = $true; sortOrder = 2; stockUnitsPerPortion = 1 }) }
    $r = Api $AD Post '/api/menu-items' $body $null 'menu.create'
    if (Ok $r) { $created++; $have[$code] = $r.data.id } else { $createFails++; if ($createFails -le 3) { Note "menu create $code failed: $($r.code) $($r.msg)" } }
  }
}
# Scenario items: the owner's Rs40 + Rs5 parcel Idli, an exact-stock item, an approximate-stock item, a two-portion biryani.
function EnsureItem($code, $body) { if ($have.ContainsKey($code)) { return $have[$code] }; $r = Api $AD Post '/api/menu-items' $body; if (Ok $r) { $have[$code] = $r.data.id; return $r.data.id }; Note "scenario item $code failed: $($r.code) $($r.msg)"; $null }
$tiffCat = ($cats + @((Api $AD Get '/api/categories').data) | Where-Object name -eq 'Tiffin' | Select-Object -First 1).id
$idliId = EnsureItem 'BDIDLI' @{ categoryId = $tiffCat; name = 'BD Idli'; code = 'BDIDLI'; price = 40; taxId = $gst5; preparationStationId = $stTiff; packagingCharge = 5; requiresPreparation = $true; isAvailable = $true }
$vadaId = EnsureItem 'BDVADA' @{ categoryId = $tiffCat; name = 'BD Vada (limited)'; code = 'BDVADA'; price = 50; taxId = $gst5; preparationStationId = $stTiff; requiresPreparation = $true; isAvailable = $true }
$payId = EnsureItem 'BDPAYA' @{ categoryId = $tiffCat; name = 'BD Payasam (pot)'; code = 'BDPAYA'; price = 60; taxId = $gst5; preparationStationId = $stMain; requiresPreparation = $true; isAvailable = $true }
$biryId = EnsureItem 'BDBIRY' @{ categoryId = $tiffCat; name = 'BD Mutton Biryani'; code = 'BDBIRY'; price = 320; taxId = $gst5; preparationStationId = $stMain; packagingCharge = 10; requiresPreparation = $true; isAvailable = $true; portions = @(@{ name = 'Half'; price = 190; isDefault = $false; sortOrder = 1; stockUnitsPerPortion = 0.5 }, @{ name = 'Full'; price = 320; isDefault = $true; sortOrder = 2; stockUnitsPerPortion = 1 }) }
$sv = Api $AD Patch "/api/menu-items/$vadaId/stock" @{ mode = 'Exact'; quantity = 3 }
$sp = Api $AD Patch "/api/menu-items/$payId/stock" @{ mode = 'Approximate'; quantity = 12 }
Check 'stock: BD Vada exact 3, BD Payasam approximate 12' ((Ok $sv) -and (Ok $sp)) "$($sv.code)/$($sp.code) $($sv.msg) $($sp.msg)"
$menu = (Api $AD Get '/api/menu').data
Check 'menu has 200+ items' (@($menu.items).Count -ge 200) "items=$(@($menu.items).Count) created now=$created failed=$createFails"

# Staff: 6 waiters, 2 cashiers, 2 kitchen, 1 manager.
$staff = @(1..6 | ForEach-Object { @{ n = "bdwaiter$_"; r = 'Waiter' } }) + @(@{ n = 'bdcashier1'; r = 'Cashier' }, @{ n = 'bdcashier2'; r = 'Cashier' }, @{ n = 'bdkitchen1'; r = 'Kitchen' }, @{ n = 'bdkitchen2'; r = 'Kitchen' }, @{ n = 'bdmanager'; r = 'Manager' })
foreach ($u in $staff) { $null = Api $AD Post '/api/users' @{ username = $u.n; displayName = $u.n; password = $pw; roles = @($u.r); mustChangePassword = $false } }
$W = @{}; foreach ($i in 1..6) { $W[$i] = Login "bdwaiter$i" $pw }
$C1 = Login 'bdcashier1' $pw 'BD-TILL1'; $C2 = Login 'bdcashier2' $pw 'BD-TILL2'
$K1 = Login 'bdkitchen1' $pw; $K2 = Login 'bdkitchen2' $pw; $M = Login 'bdmanager' $pw
Check 'all 11 staff signed in' ((@($W.Values | Where-Object { $_ }).Count -eq 6) -and $C1 -and $C2 -and $K1 -and $K2 -and $M)
$approval = @{ approverUsername = 'bdmanager'; approverPassword = $pw }

$methods = @((Api $C1 Get '/api/payment-methods').data)
$cash = ($methods | Where-Object code -eq 'CASH').id; $upi = ($methods | Where-Object code -eq 'UPI').id; $card = ($methods | Where-Object code -eq 'CARD').id
$den = @((Api $C1 Get '/api/denominations').data)
function Den($v) { ($den | Where-Object { [decimal]$_.value -eq $v -and $_.kind -eq 'Note' } | Select-Object -First 1).id }

# Menu helpers: plain item lines, picked by code.
$byCode = @{}; foreach ($i in @($menu.items)) { if ($i.code) { $byCode[$i.code] = $i } }
function It($code) { $byCode[$code] }
function L($code, $q, $extra = @{}) { $it = It $code; $l = @{ menuItemId = $it.id; quantity = $q }; $p = @($it.portions | Where-Object isActive); if ($p.Count -gt 1) { $l.portionId = ($p | Where-Object isDefault | Select-Object -First 1).id }; foreach ($k in $extra.Keys) { $l[$k] = $extra[$k] }; $l }
function Tables($tok = $W[1]) { $sw = [Diagnostics.Stopwatch]::StartNew(); $r = (Api $tok Get '/api/tables'); Rec 'table.refresh' $sw.ElapsedMilliseconds; @($r.data.sections.tables) }
function Tbl($code, $tok = $W[1]) { Tables $tok | Where-Object { $_.code -eq $code } | Select-Object -First 1 }
function Order($id, $tok = $AD) { (Api $tok Get "/api/orders/$id").data }
function Bill($id, $tok = $C1) { (Api $tok Get "/api/billing/$id").data }
function Ticket($id) { (Api $K1 Get "/api/kitchen/orders/$id").data }
function OpenTickets($o) { @($o.tickets | Where-Object { $_.status -notin 'Completed', 'Cancelled' }) }
function Cook($o, $how = 'pickup', $wtok = $null) {
  foreach ($t in (OpenTickets $o)) {
    $a = Api $K1 Post "/api/kitchen/orders/$($t.id)/accept" $null $null 'kitchen.accept'
    $b = Api $K1 Post "/api/kitchen/orders/$($t.id)/ready" $null $null 'kitchen.ready'
    $c = switch ($how) { 'serve' { Api $K1 Post "/api/kitchen/orders/$($t.id)/serve" } 'handover' { Api $C1 Post "/api/kitchen/orders/$($t.id)/handover" @{ collectedBy = 'customer' } } default { Api $(if ($wtok) { $wtok } else { $W[1] }) Post "/api/kitchen/orders/$($t.id)/pickup" $null $null 'kitchen.pickup' } }
    if (-not ((Ok $a) -and (Ok $b) -and (Ok $c))) { Note "cook ticket $($t.id) accept=$($a.code) ready=$($b.code) $how=$($c.code) $($a.msg) $($b.msg) $($c.msg)" }
  }
}
function NewOrder($tok, $body, $op = 'order.submit', $key = $null) { $b = @{ orderType = 'DineIn'; submit = $true }; foreach ($k in $body.Keys) { $b[$k] = $body[$k] }; if (-not $key) { $key = K }; Api $tok Post '/api/orders' $b $key $op }
function AddOn($tok, $orderId, $items) { Api $tok Post "/api/orders/$orderId/items" @{ items = @($items) } (K) 'order.addon' }
function ReqBill($tok, $orderId) { Api $tok Post "/api/orders/$orderId/request-bill" $null (K) 'bill.request' }
$billIds = New-Object System.Collections.Generic.HashSet[int]
function Pay($tok, $billId, $method, $amount, $tendered = $null, $ref = $null) {
  $cl = Api $tok Post "/api/billing/$billId/claim" @{ override = $false } $null 'bill.claim'
  $rv = if ($cl.data) { $cl.data.rowVersion } else { (Bill $billId $tok).rowVersion }
  $b = @{ paymentMethodId = $method; amount = $amount; rowVersion = $rv }; if ($null -ne $tendered) { $b.tendered = $tendered }; if ($ref) { $b.reference = $ref } elseif ($method -ne $cash) { $b.reference = 'REF' + (Get-Random -Maximum 999999) }
  [void]$billIds.Add([int]$billId)
  Api $tok Post "/api/billing/$billId/payments" $b (K) 'payment'
}
function PayFull($tok, $billId, $method) { $b = Bill $billId $tok; $due = [decimal]$b.balanceDue; $t = if ($method -eq $cash) { [math]::Ceiling($due / 100) * 100 } else { $null }; Pay $tok $billId $method $due $t }

$usedTables = New-Object System.Collections.Generic.HashSet[string]
# A table nobody sits at, not handed out yet (so concurrent picks get different tables). Handed-out tables become reusable
# once they are free again (the claim list is cleared when nothing else is left).
function FreeTable([int]$cap) {
  $pick = { Tables | Where-Object { $_.capacity -eq $cap -and -not $usedTables.Contains($_.code) -and $_.status -eq 'Available' -and -not $_.tableGroupId -and @($_.chairs | Where-Object status -ne 'Free').Count -eq 0 } | Select-Object -First 1 }
  $t = & $pick
  if (-not $t) { $usedTables.Clear(); $t = & $pick }
  if ($t) { [void]$usedTables.Add($t.code) } else { Note "no free $cap-seat table left" }
  $t
}
function ChairsOf($code) { @((Tbl $code).chairs) }
function ChairStr($code) { (ChairsOf $code | ForEach-Object { "$($_.number):$($_.status)$($_.billLetter)" }) -join ' ' }
function NewestTicket($o) { @($o.tickets) | Sort-Object id | Select-Object -Last 1 }
function TicketQty($t) { [int](@($t.items) | Measure-Object -Property quantity -Sum).Sum }

# ======================================================================= OPENING ========================================
Phase 'OPENING (two cashier tills open with a float)'
$s1 = (Api $C1 Get '/api/shifts/current').data
if (-not $s1) { $o = Api $C1 Post '/api/shifts' @{ counts = @(@{ denominationId = (Den 500); quantity = 4 }) }; $s1 = $o.data; Check 'till 1 opened, float Rs2000' (Ok $o) "$($o.code) $($o.msg)" }
$s2 = (Api $C2 Get '/api/shifts/current').data
if (-not $s2) { $o = Api $C2 Post '/api/shifts' @{ counts = @(@{ denominationId = (Den 500); quantity = 2 }, @{ denominationId = (Den 100); quantity = 5 }) }; $s2 = $o.data; Check 'till 2 opened, float Rs1500' (Ok $o) "$($o.code) $($o.msg)" }
Check 'two separate shifts' ($s1.id -and $s2.id -and $s1.id -ne $s2.id) "shift1=$($s1.id) float=$($s1.floatAmount) shift2=$($s2.id) float=$($s2.floatAmount)"

# ======================================================================= BREAKFAST ======================================
Phase 'BREAKFAST'
$t4 = FreeTable 4
$r = NewOrder $W[1] @{ tableId = $t4.id; guestCount = 2; chairNumbers = @(1, 2); items = @((L 'B0102' 2 @{ notes = 'less oil, no onion' }), (L 'B0201' 2), (L 'B0901' 2)) }
$gA = $r.data
Check 'BF1 group 1 (2 guests) on chairs 1-2, waiter1' ((Ok $r) -and $gA.id) "order #$($gA.orderNumber) letter=$($gA.billLetter) tickets=$(@($gA.tickets).Count) $($r.ms) ms $($r.msg)"
$r = NewOrder $W[2] @{ tableId = $t4.id; guestCount = 2; chairNumbers = @(3, 4); items = @((L 'B0101' 3)) }
$gB = $r.data
Check 'BF2 independent group 2 (2 guests) on chairs 3-4, waiter2, own bill' ((Ok $r) -and $gB.id -and $gB.id -ne $gA.id -and $gB.billLetter -ne $gA.billLetter) "order #$($gB.orderNumber) letter=$($gB.billLetter) chairs=$(ChairStr $t4.code)"
$r = NewOrder $W[3] @{ tableId = $t4.id; guestCount = 1; chairNumbers = @(2); items = @((L 'B0103' 1)) }
Check 'BF3 a third party cannot take occupied chair 2' ($r.code -eq 409) "code=$($r.code) $($r.msg)"
Check 'BF4 station split: Tiffin/Dosa food and Bar coffee get separate KOTs' (@($gA.tickets).Count -ge 2) "tickets=$((@($gA.tickets) | ForEach-Object { "$($_.id):$($_.stationName)" }) -join ',')"
$tiffT = @($gA.tickets) | Where-Object { @((Ticket $_.id).items).Count -ge 2 } | Select-Object -First 1
if (-not $tiffT) { $tiffT = @($gA.tickets)[0] }
$tiffK = Ticket $tiffT.id
Check 'BF5 cooking note reaches the kitchen ticket' ((($tiffK | ConvertTo-Json -Depth 8) -match 'no onion')) "ticket $($tiffT.id)"
$acc = Api $K1 Post "/api/kitchen/orders/$($tiffT.id)/accept" $null $null 'kitchen.accept'
$tiffK = Ticket $tiffT.id
Check 'BF6 kitchen Accept immediately starts preparation' ((Ok $acc) -and $tiffK.status -eq 'Preparing') "status=$($tiffK.status) $($acc.ms) ms $($acc.msg)"
$barT = @($gA.tickets) | Where-Object { $_.id -ne $tiffT.id } | Select-Object -First 1
$null = Api $K2 Post "/api/kitchen/orders/$($barT.id)/accept"; $null = Api $K2 Post "/api/kitchen/orders/$($barT.id)/ready"
$pk = Api $W[1] Post "/api/kitchen/orders/$($barT.id)/pickup" $null $null 'kitchen.pickup'
$oA = Order $gA.id
Check 'BF7 partial readiness: coffee picked up, dosa still Preparing, order not complete' ((Ok $pk) -and (Ticket $tiffT.id).status -eq 'Preparing' -and $oA.status -notin 'Served', 'Completed', 'Paid') "order=$($oA.status) coffee=$((Ticket $barT.id).status) $($pk.msg)"
foreach ($n in 1..2) {
  $before = @($oA.tickets).Count
  $r = AddOn $W[1] $gA.id @((L 'B0202' 2))
  $oA = $r.data; $nt = Ticket (NewestTicket $oA).id
  Check "BF8.$n customer asks for 2 more Masala Dosa: same order, one new KOT with only the 2" ((Ok $r) -and $oA.id -eq $gA.id -and @($oA.tickets).Count -eq $before + 1 -and (TicketQty $nt) -eq 2 -and @($nt.items).Count -eq 1) "tickets $before->$(@($oA.tickets).Count) new=$((@($nt.items) | ForEach-Object { "$($_.quantity)x$($_.name)" }) -join ',') $($r.ms) ms $($r.msg)"
}
# Group 2 is in a hurry and wants to pay while its food is still cooking.
$tB = @($gB.tickets)[0]; $null = Api $K1 Post "/api/kitchen/orders/$($tB.id)/accept"
$rb0 = ReqBill $W[2] $gB.id
Note "dine-in bill while food is Preparing: $($rb0.code) $($rb0.msg)"
# Food Ready on the pass but not yet carried: the group pays; payment must not mark the food served.
$null = Api $K1 Post "/api/kitchen/orders/$($tB.id)/ready"
$rb = if (Ok $rb0) { $rb0 } else { ReqBill $W[2] $gB.id }
$p = PayFull $C1 $rb.data.id $upi
$tBk = Ticket $tB.id; $ch = ChairsOf $t4.code
Check 'BF9 payment does not complete Ready food that is still on the pass' ((Ok $p) -and $tBk.status -eq 'Ready') "bill=$($rb.code) pay=$($p.code) ticket=$($tBk.status) $($rb.msg) $($p.msg)"
Check 'BF10 paid group stays seated (chairs 3-4 still held) until Departed' (@($ch | Where-Object { $_.number -in 3, 4 -and $_.status -eq 'Free' }).Count -eq 0) (ChairStr $t4.code)
$pk = Api $W[2] Post "/api/kitchen/orders/$($tB.id)/pickup"
$dp = Api $W[2] Post "/api/orders/$($gB.id)/departed" $null $null 'order.departed'
$ch = ChairsOf $t4.code
Check 'BF11 group 2 leaves: chairs 3-4 free, group 1 keeps 1-2 and keeps eating' ((Ok $dp) -and @($ch | Where-Object { $_.number -in 3, 4 -and $_.status -eq 'Free' }).Count -eq 2 -and @($ch | Where-Object { $_.number -in 1, 2 -and $_.status -eq 'Occupied' }).Count -eq 2 -and (Order $gA.id).status -notin 'Paid', 'Completed', 'Cancelled') "pickup=$($pk.code) dep=$($dp.code) $(ChairStr $t4.code) $($dp.msg)"

# Counter takeaway with portions and parcel charges (owner rule: 4 x 40 + 5 = 165 before GST).
$halfId = (@((It 'BDBIRY').portions) | Where-Object name -eq 'Half').id
$r = NewOrder $C1 @{ orderType = 'Takeaway'; guestCount = 1; customerName = 'Breakfast parcel'; items = @(@{ menuItemId = $idliId; quantity = 4; isParcel = $true }, @{ menuItemId = $biryId; quantity = 1; isParcel = $true; portionId = $halfId }) }
$tw = $r.data; $li = @($tw.items) | Where-Object menuItemId -eq $idliId; $lb = @($tw.items) | Where-Object menuItemId -eq $biryId
Check 'BF12 takeaway Idli x4 parcel = 4 x 40 + 5 once = 165' ((Ok $r) -and [decimal]$li.lineTotal -eq 165) "unit=$($li.unitPrice) packing=$($li.packagingCharge) perLine=$($li.packagingPerLine) line=$($li.lineTotal) $($r.msg)"
Check 'BF13 Half biryani parcel = 190 + 10 packing' ([decimal]$lb.lineTotal -eq 200) "portion=$($lb.portionName) unit=$($lb.unitPrice) line=$($lb.lineTotal)"
$rb = ReqBill $C1 $tw.id; $bt = Bill $rb.data.id
Check 'BF14 takeaway bill: food 350 + parcel 15 = 365 before GST' ([decimal]$bt.foodSubtotal -eq 350 -and [decimal]$bt.parcelCharges -eq 15 -and [decimal]$bt.subtotal -eq 365) "food=$($bt.foodSubtotal) parcel=$($bt.parcelCharges) sub=$($bt.subtotal) tax=$($bt.taxAmount) total=$($bt.grandTotal)"
$p = Pay $C1 $bt.id $cash ([decimal]$bt.grandTotal) 500
$pb = Bill $bt.id
Check 'BF15 cash Rs500 tendered: change returned, bill settled' ((Ok $p) -and $pb.status -eq 'Settled' -and [decimal](@($pb.payments)[0].changeAmount) -eq (500 - [decimal]$bt.grandTotal)) "total=$($bt.grandTotal) change=$(@($pb.payments)[0].changeAmount) status=$($pb.status) $($p.msg)"
$h = $null
foreach ($t in @($tw.tickets)) { $null = Api $K1 Post "/api/kitchen/orders/$($t.id)/accept"; $null = Api $K1 Post "/api/kitchen/orders/$($t.id)/ready"; $h = Api $C1 Post "/api/kitchen/orders/$($t.id)/handover" @{ collectedBy = 'customer' } }
Check 'BF16 counter hands the parcel over (cashier)' (Ok $h) "code=$($h.code) $($h.msg)"

# Dine-in draft: one line switched to parcel before the KOT is sent.
$t2 = FreeTable 2
$r = NewOrder $W[4] @{ tableId = $t2.id; guestCount = 2; chairNumbers = @(1, 2); submit = $false; items = @((L 'B0105' 2), (L 'B0106' 1)) }
$dr = $r.data
$items = @((L 'B0105' 2), (L 'B0106' 1 @{ isParcel = $true }))
$pu = Api $W[4] Put "/api/orders/$($dr.id)/items" @{ items = $items; rowVersion = $dr.rowVersion }
$sb = Api $W[4] Post "/api/orders/$($dr.id)/submit" $null (K) 'order.submit'
$dl = @((Order $dr.id).items) | Where-Object menuItemId -eq (It 'B0106').id
Check 'BF17 customer asks to pack one dish before the KOT: parcel line with packing once' ((Ok $r) -and (Ok $pu) -and (Ok $sb) -and $dl.isParcel -and [decimal]$dl.lineTotal -eq ([decimal]$dl.unitPrice + [decimal]$dl.packagingCharge)) "draft=$($r.code) put=$($pu.code) submit=$($sb.code) parcel=$($dl.isParcel) unit=$($dl.unitPrice) pack=$($dl.packagingCharge) line=$($dl.lineTotal) $($r.msg) $($pu.msg) $($sb.msg)"
Note "dine-in -> parcel AFTER the KOT is sent: no endpoint changes a sent line (amend kinds: Cancel/QtyReduce/NoteFix/ModifierFix); the waiter adds a parcel line instead."
$r = AddOn $W[1] $gA.id @((L 'B0101' 2 @{ isParcel = $true }))
$pl = @($r.data.items) | Sort-Object id | Select-Object -Last 1
Check 'BF18 group 1 adds 2 Idli to take home as a parcel add-on' ((Ok $r) -and $pl.isParcel) "line=$($pl.lineTotal) pack=$($pl.packagingCharge) $($r.msg)"

# ======================================================================= LUNCH RUSH =====================================
Phase 'LUNCH RUSH'
$ja = FreeTable 4; $jb = FreeTable 6
$j = Api $W[3] Post '/api/tables/join' @{ primaryTableId = $ja.id; tableIds = @($ja.id, $jb.id) }
Check 'L1 join a 4-seat and a 6-seat table' (Ok $j) "$($ja.code)+$($jb.code) $($j.code) $($j.msg)"
$refs = @(1..4 | ForEach-Object { @{ tableCode = $ja.code; chairNumber = $_ } }) + @(1..6 | ForEach-Object { @{ tableCode = $jb.code; chairNumber = $_ } })
$r = NewOrder $W[3] @{ tableId = $ja.id; guestCount = 10; chairRefs = $refs; items = @((L 'B0301' 6), (L 'B0302' 4), (L 'B0801' 10)) }
$gJ = $r.data
Check 'L2 one order for the 10 guests on both tables' ((Ok $r) -and $gJ.id) "order #$($gJ.orderNumber) chairs=$(@($gJ.chairs).Count) $($r.ms) ms $($r.msg)"
$jbNow = Tbl $jb.code $W[3]
Check 'L3 opening the 6-seat table leads to the same order' ($jbNow.currentOrderId -eq $gJ.id -or $jbNow.groupOrderNumber -eq $gJ.orderNumber) "currentOrderId=$($jbNow.currentOrderId) group=$($jbNow.groupOrderNumber) chairs=$(ChairStr $jb.code)"
$r = AddOn $W[3] $gJ.id @((L 'B0804' 4 @{ servingTableId = $jb.id }))
$nt = Ticket (NewestTicket $r.data).id
Check 'L4 juice for the 6-seat end: same order, new KOT with only the 4 juices' ((Ok $r) -and $r.data.id -eq $gJ.id -and (TicketQty $nt) -eq 4) "kot qty=$(TicketQty $nt) table=$($nt.tableCode) $($r.msg)"
Cook (Order $gJ.id) 'pickup' $W[3]
$rb = ReqBill $W[3] $gJ.id; $bj = Bill $rb.data.id
$p1 = Pay $C2 $bj.id $card 1000
$bj = Bill $bj.id
$p2 = Pay $C2 $bj.id $cash ([decimal]$bj.balanceDue) ([math]::Ceiling([decimal]$bj.balanceDue / 500) * 500)
$bj = Bill $bj.id
Check 'L5 one bill for the party, card 1000 + cash balance' ((Ok $p1) -and (Ok $p2) -and $bj.status -eq 'Settled' -and [decimal]$bj.balanceDue -eq 0) "total=$($bj.grandTotal) payments=$(@($bj.payments).Count) $($p1.msg) $($p2.msg)"
$dp = Api $W[3] Post "/api/orders/$($gJ.id)/departed" $null $null 'order.departed'
$occ = @(ChairsOf $ja.code | Where-Object status -ne 'Free').Count + @(ChairsOf $jb.code | Where-Object status -ne 'Free').Count
Check 'L6 party leaves: all 10 chairs on both tables free' ((Ok $dp) -and $occ -eq 0) "occupied left=$occ $($dp.msg) A=$((Tbl $ja.code).status) B=$((Tbl $jb.code).status)"

# Six waiters send orders at the same moment.
$rushTables = 1..6 | ForEach-Object { FreeTable 4 }
$specs = for ($i = 0; $i -lt 6; $i++) { @{ tok = $W[$i + 1]; method = 'Post'; path = '/api/orders'; key = (K); op = 'order.submit.concurrent'; body = @{ orderType = 'DineIn'; submit = $true; tableId = $rushTables[$i].id; guestCount = 3; chairNumbers = @(1, 2, 3); items = @((L ('B04{0:00}' -f ($i + 1)) 2), (L ('B05{0:00}' -f ($i + 1)) 1), (L 'B0902' 3)) } } }
$res = Par $specs
$rush = @($res | ForEach-Object { $_.data })
Check 'L7 six waiters submit at once: six distinct orders' (@($res | Where-Object { $_.code -in 200, 201 }).Count -eq 6 -and @($rush.id | Select-Object -Unique).Count -eq 6) "codes=$(($res | ForEach-Object code) -join ',') ms=$(($res | ForEach-Object ms) -join ',') $(($res | Where-Object { $_.code -notin 200,201 } | ForEach-Object msg) -join ' / ')"

# Stock: two waiters race for the last 3 Vada.
$sa = FreeTable 2; $sb2 = FreeTable 2
$res = Par @(@{ tok = $W[1]; method = 'Post'; path = '/api/orders'; key = (K); op = 'order.submit.concurrent'; body = @{ orderType = 'DineIn'; submit = $true; tableId = $sa.id; guestCount = 2; chairNumbers = @(1, 2); items = @(@{ menuItemId = $vadaId; quantity = 2 }) } }, @{ tok = $W[2]; method = 'Post'; path = '/api/orders'; key = (K); op = 'order.submit.concurrent'; body = @{ orderType = 'DineIn'; submit = $true; tableId = $sb2.id; guestCount = 2; chairNumbers = @(1, 2); items = @(@{ menuItemId = $vadaId; quantity = 2 }) } })
$won = @($res | Where-Object { $_.code -in 200, 201 }); $lost = @($res | Where-Object { $_.code -notin 200, 201 })
$left = ((Api $W[1] Get '/api/menu').data.items | Where-Object id -eq $vadaId).stockRemaining
Check 'L8 last-3 Vada race: exactly one order of 2 wins, the other is refused, 1 left' ($won.Count -eq 1 -and $lost.Count -eq 1 -and [int]$left -eq 1) "codes=$(($res | ForEach-Object code) -join ',') left=$left loser=$($lost.msg)"
$winOrder = $won[0].data
$loserTable = if ($res[0].code -in 200, 201) { $sb2 } else { $sa }
$r = NewOrder $W[2] @{ tableId = $loserTable.id; guestCount = 2; chairNumbers = @(1, 2); items = @(@{ menuItemId = $vadaId; quantity = 1 }) }
$mi = (Api $W[2] Get '/api/menu').data.items | Where-Object id -eq $vadaId
Check 'L9 the last Vada sells; item then shows sold out' ((Ok $r) -and [int]$mi.stockRemaining -eq 0 -and -not $mi.isAvailable) "remaining=$($mi.stockRemaining) available=$($mi.isAvailable) $($r.msg)"
$vadaOrder = $r.data
$r2 = AddOn $W[2] $vadaOrder.id @(@{ menuItemId = $vadaId; quantity = 1 })
Check 'L10 sold-out Vada refused on an add-on' ($r2.code -ge 400) "code=$($r2.code) $($r2.msg)"
$rf = Api $K1 Patch "/api/menu-items/$vadaId/stock" @{ mode = 'Exact'; quantity = 5; add = $true }
if (-not (Ok $rf)) { Note "stock refill by kitchen: $($rf.code) $($rf.msg)"; $rf = Api $M Patch "/api/menu-items/$vadaId/stock" @{ mode = 'Exact'; quantity = 5; add = $true } }
$r3 = AddOn $W[2] $vadaOrder.id @(@{ menuItemId = $vadaId; quantity = 1 })
$mi = (Api $W[2] Get '/api/menu').data.items | Where-Object id -eq $vadaId
Check 'L11 kitchen refills 5 Vada: orderable again (5 -> 4 after the add-on)' ((Ok $rf) -and (Ok $r3) -and [int]$mi.stockRemaining -eq 4) "refill=$($rf.code) addon=$($r3.code) left=$($mi.stockRemaining) $($rf.msg) $($r3.msg)"
$r = AddOn $W[2] $vadaOrder.id @(@{ menuItemId = $payId; quantity = 3 })
$pm = (Api $W[2] Get '/api/menu').data.items | Where-Object id -eq $payId
Check 'L12 approximate-stock Payasam counts down (12 -> 9)' ((Ok $r) -and [int]$pm.stockRemaining -eq 9) "remaining=$($pm.stockRemaining) mode=$($pm.stockMode) $($r.msg)"

# Cancellations before and after preparation.
$cx = $rush[0]
$cxo = Order $cx.id; $lineNew = @($cxo.items) | Where-Object { $_.menuItemId -eq (It 'B0902').id } | Select-Object -First 1
$cn1 = Api $W[1] Post "/api/orders/$($cx.id)/items/$($lineNew.id)/cancel" @{ reason = 'customer changed mind' }
if (-not (Ok $cn1)) { Note "cancel before prep by waiter alone: $($cn1.code) $($cn1.msg)"; $cn1 = Api $W[1] Post "/api/orders/$($cx.id)/items/$($lineNew.id)/cancel" @{ reason = 'customer changed mind'; approval = $approval } }
$ln = @((Order $cx.id).items) | Where-Object id -eq $lineNew.id
Check 'L13 cancel a line before the kitchen starts' ((Ok $cn1) -and $ln.status -eq 'Cancelled') "code=$($cn1.code) status=$($ln.status) $($cn1.msg)"
$cy = $rush[1]; $cyo = Order $cy.id
$prepT = @($cyo.tickets)[0]; $null = Api $K1 Post "/api/kitchen/orders/$($prepT.id)/accept"
$cyk = Ticket $prepT.id; $prepItem = @($cyk.items)[0]
$lineP = @($cyo.items) | Where-Object { $_.id -eq $prepItem.orderItemId } | Select-Object -First 1
if (-not $lineP) { $lineP = @($cyo.items) | Where-Object { $_.menuItemId -eq (It 'B0402').id } | Select-Object -First 1 }
$cn2 = Api $W[2] Post "/api/orders/$($cy.id)/items/$($lineP.id)/cancel" @{ reason = 'guest left before food'; disposition = 'Waste' }
$cn2first = $cn2
if (-not (Ok $cn2)) { $cn2 = Api $W[2] Post "/api/orders/$($cy.id)/items/$($lineP.id)/cancel" @{ reason = 'guest left before food'; disposition = 'Waste'; approval = $approval } }
$lnP = @((Order $cy.id).items) | Where-Object id -eq $lineP.id
Check 'L14 cancel after preparation started needs a manager, food written off' ((Ok $cn2) -and -not (Ok $cn2first) -and $lnP.status -eq 'Cancelled') "without approval=$($cn2first.code) with=$($cn2.code) status=$($lnP.status) $($cn2first.msg) $($cn2.msg)"
$am = (Api $K1 Get "/api/kitchen/orders/$($prepT.id)/amendments").data
Check 'L15 kitchen sees the cancellation on its ticket' (@($am).Count -ge 1) "amendments=$(@($am).Count)"

# Complaint before pickup (waiter spots the wrong garnish on the pass): the Ready ticket goes back to the kitchen.
$cz = $rush[2]; $czo = Order $cz.id
$zt = @($czo.tickets)[0]; $null = Api $K1 Post "/api/kitchen/orders/$($zt.id)/accept"; $null = Api $K1 Post "/api/kitchen/orders/$($zt.id)/ready"
$rc = Api $K1 Post "/api/kitchen/orders/$($zt.id)/recall" @{ reason = 'wrong garnish, redo' }
if (-not (Ok $rc)) { $rc2 = Api $M Post "/api/kitchen/orders/$($zt.id)/recall" @{ reason = 'wrong garnish, redo' }; Note "recall by kitchen: $($rc.code) $($rc.msg); by manager: $($rc2.code) $($rc2.msg)"; $rc = $rc2 }
$ztk = Ticket $zt.id
Check 'L16 Ready dish sent back to the kitchen (recall) before it reaches the table' ((Ok $rc) -and $ztk.status -notin 'Completed', 'Cancelled', 'Ready') "status=$($ztk.status) $($rc.msg)"
Cook (Order $cz.id) 'pickup' $W[3]
# Complaint after eating started (too salty): remake on a new KOT, the first plate comped on the bill.
$czo = Order $cz.id; $orig = @($czo.items) | Where-Object { $_.status -ne 'Cancelled' } | Select-Object -First 1
$rm = AddOn $W[3] $cz.id @(@{ menuItemId = $orig.menuItemId; quantity = 1; notes = 'REMAKE - complaint: too salty' })
$rmT = Ticket (NewestTicket $rm.data).id
Check 'L16b remake goes to the kitchen as a new KOT with the complaint note' ((Ok $rm) -and (($rmT | ConvertTo-Json -Depth 6) -match 'REMAKE')) "ticket=$($rmT.id) $($rm.msg)"
Cook (Order $cz.id) 'pickup' $W[3]
$rb = ReqBill $W[3] $cz.id; $bz = Bill $rb.data.id
$cl = Api $C1 Post "/api/billing/$($bz.id)/claim" @{ override = $false }
$compLine = @($bz.items)[0]
$dsc = Api $C1 Put "/api/billing/$($bz.id)/items/discount" @{ billItemId = $compLine.id; type = 'Percentage'; value = 100; reason = 'complaint: dish comped'; approval = $approval; rowVersion = $cl.data.rowVersion }
$bz2 = Bill $bz.id
Check 'L17 manager comps the complained dish on the bill' ((Ok $dsc) -and [decimal]$bz2.itemDiscountAmount -eq [decimal]$compLine.lineSubtotal -and [decimal]$bz2.grandTotal -lt [decimal]$bz.grandTotal) "comp=$($bz2.itemDiscountAmount) line=$($compLine.lineSubtotal) total $($bz.grandTotal)->$($bz2.grandTotal) $($dsc.msg)"
$p = PayFull $C1 $bz.id $upi
Check 'L18 complained table pays the rest by UPI' (Ok $p) $p.msg

# Seat change, extra guest, table move.
$sc = $rush[3]; $sco = Order $sc.id; $tsc = Tbl $sco.tableCode
$add = @($tsc.chairs | Where-Object number -eq 4).id; $rem = @($tsc.chairs | Where-Object number -eq 1).id
$cc = Api $W[4] Post "/api/orders/$($sc.id)/chairs/change" @{ addChairIds = @($add); removeChairIds = @($rem); reason = 'Moved'; rowVersion = $sco.rowVersion }
Check 'L19 guest swaps chair 1 for chair 4 (same bill letter)' ((Ok $cc) -and (ChairStr $tsc.code) -match '1:Free' -and (ChairStr $tsc.code) -match '4:Occupied') "$(ChairStr $tsc.code) $($cc.msg)"
$ex = Api $W[4] Post "/api/orders/$($sc.id)/chairs" @{ chairNumbers = @(1); guestCount = 4 }
$sco = Order $sc.id
Check 'L20 a fourth guest joins the group: chair 1 added, 4 guests' ((Ok $ex) -and [int]$sco.guestCount -eq 4 -and @($sco.chairs | Where-Object isActive).Count -eq 4) "guests=$($sco.guestCount) $(ChairStr $tsc.code) $($ex.msg)"
$mvT = FreeTable 6
$mv = Api $W[4] Post "/api/orders/$($sc.id)/move" @{ targetTableId = $mvT.id; targetChairNumbers = @(1, 2, 3, 4); rowVersion = $sco.rowVersion }
$sco = Order $sc.id
Check 'L21 group moves to a 6-seat table: old table freed, chairs follow' ((Ok $mv) -and $sco.tableCode -eq $mvT.code -and @(ChairsOf $tsc.code | Where-Object status -ne 'Free').Count -eq 0) "now=$($sco.tableCode) old=$(ChairStr $tsc.code) new=$(ChairStr $mvT.code) $($mv.msg)"

# Separate bills (split) for one group.
$sp = $rush[4]; Cook (Order $sp.id) 'serve'
$rb = ReqBill $W[5] $sp.id; $bs = Bill $rb.data.id
$cl = Api $C2 Post "/api/billing/$($bs.id)/claim" @{ override = $false }
$its = @($bs.items)
# Parts are the lines that move to a bill of their own; the rest stays on this bill.
$spl = Api $C2 Post "/api/billing/$($bs.id)/split" @{ parts = @(@{ billItemIds = @($its[0].id) }); rowVersion = $cl.data.rowVersion }
$first = Bill $bs.id; $parts = @($first) + @(@($first.siblingBillIds) | Where-Object { $_ -ne $first.id } | ForEach-Object { Bill $_ })
$partSum = [decimal](($parts | ForEach-Object { [decimal]$_.grandTotal }) | Measure-Object -Sum).Sum
Check 'L22 one guest wants a separate bill: split into 2, totals add up (within Rs1 round-off)' ((Ok $spl) -and $parts.Count -eq 2 -and [math]::Abs($partSum - [decimal]$bs.grandTotal) -le 1) "original=$($bs.grandTotal) parts=$(($parts | ForEach-Object grandTotal) -join '+')=$partSum $($spl.msg)"
$pa = PayFull $C2 $parts[0].id $upi; $pbb = PayFull $C2 $parts[-1].id $cash
Check 'L23 part A paid by UPI, part B by cash' ((Ok $pa) -and (Ok $pbb)) "$($pa.msg) $($pbb.msg)"

# Combined bill across two waiters (owner allows the cashier to combine).
$cbA = $rush[5]; Cook (Order $cbA.id) 'serve'
$t6 = FreeTable 4
$r = NewOrder $W[5] @{ tableId = $t6.id; guestCount = 2; chairNumbers = @(1, 2); items = @((L 'B0601' 2), (L 'B0612' 4)) }
$cbB = $r.data; Cook $cbB 'pickup' $W[5]
$b1 = ReqBill $W[6] $cbA.id; $b2 = ReqBill $W[5] $cbB.id
$sum = [decimal]$b1.data.grandTotal + [decimal]$b2.data.grandTotal
$cb = Api $C2 Post '/api/billing/combine' @{ billIds = @($b1.data.id, $b2.data.id) }
Check 'L24 two families (two waiters) pay together: cashier combines' ((Ok $cb) -and [math]::Abs([decimal]$cb.data.grandTotal - $sum) -le 1) "combined=$($cb.data.grandTotal) separate sum=$sum $($cb.msg)"
$p = PayFull $C2 $cb.data.id $card
Check 'L25 combined bill paid by card' (Ok $p) $p.msg
$null = Api $W[6] Post "/api/orders/$($cb.data.orderId)/departed"

# Discount, then partial payments.
$t7 = FreeTable 4
$r = NewOrder $W[6] @{ tableId = $t7.id; guestCount = 4; chairNumbers = @(1, 2, 3, 4); items = @((L 'B0701' 2), (L 'B0705' 2), (L 'B0903' 4)) }
$dsO = $r.data; Cook $dsO 'serve'
$rb = ReqBill $W[6] $dsO.id; $bd = Bill $rb.data.id
$cl = Api $C1 Post "/api/billing/$($bd.id)/claim" @{ override = $false }
$d1 = Api $C1 Put "/api/billing/$($bd.id)/discount" @{ type = 'Percentage'; value = 10; reason = 'regular customer'; rowVersion = $cl.data.rowVersion }
if (-not (Ok $d1)) { Note "10% discount by cashier alone: $($d1.code) $($d1.msg)"; $d1 = Api $C1 Put "/api/billing/$($bd.id)/discount" @{ type = 'Percentage'; value = 10; reason = 'regular customer'; approval = $approval; rowVersion = (Bill $bd.id).rowVersion } }
$bd2 = Bill $bd.id
Check 'L26 10% discount applied' ((Ok $d1) -and [decimal]$bd2.discountAmount -eq [math]::Round([decimal]$bd.subtotal * 0.1, 2)) "sub=$($bd.subtotal) disc=$($bd2.discountAmount) total $($bd.grandTotal)->$($bd2.grandTotal) by=$($bd2.discountApprovedBy) $($d1.msg)"
$part = [math]::Round([decimal]$bd2.grandTotal * 0.4, 0)
$pp1 = Pay $C1 $bd.id $card $part
$bd3 = Bill $bd.id
Check 'L27 partial card payment leaves a balance' ((Ok $pp1) -and $bd3.paymentStatus -eq 'PartiallyPaid' -and [decimal]$bd3.balanceDue -eq [decimal]$bd2.grandTotal - $part) "paid=$part due=$($bd3.balanceDue) status=$($bd3.status)/$($bd3.paymentStatus) $($pp1.msg)"
$pp2 = PayFull $C1 $bd.id $cash
$bd4 = Bill $bd.id
Check 'L28 balance paid in cash, bill settled' ((Ok $pp2) -and $bd4.status -eq 'Settled') "status=$($bd4.status) $($pp2.msg)"

# Waiter adds food while the cashier has the bill open.
$t8 = FreeTable 4
$r = NewOrder $W[1] @{ tableId = $t8.id; guestCount = 2; chairNumbers = @(1, 2); items = @((L 'B0201' 2)) }
$sl = $r.data; Cook $sl 'serve'
$rb = ReqBill $W[1] $sl.id; $old = Bill $rb.data.id
$cl = Api $C1 Post "/api/billing/$($old.id)/claim" @{ override = $false }
$addLate = AddOn $W[1] $sl.id @((L 'B0911' 2))
Check 'L29 add-on while the bill is open at the counter is refused with a clear reason' ($addLate.code -eq 409) "code=$($addLate.code) $($addLate.msg)"
$sln = Order $sl.id
$wd = Api $W[1] Post "/api/orders/$($sl.id)/withdraw-bill" @{ reason = 'guest ordered more coffee'; rowVersion = $sln.rowVersion }
Note "withdraw bill while cashier holds the claim: $($wd.code) $($wd.msg)"
$pOld = Api $C1 Post "/api/billing/$($old.id)/payments" @{ paymentMethodId = $cash; amount = [decimal]$old.grandTotal; tendered = [decimal]$old.grandTotal; rowVersion = $cl.data.rowVersion } (K) 'payment'
[void]$billIds.Add([int]$old.id)
if (Ok $wd) {
  Check 'L30 cashier cannot settle the withdrawn bill at the old total' (-not (Ok $pOld)) "code=$($pOld.code) $($pOld.msg)"
  $ad2 = AddOn $W[1] $sl.id @((L 'B0911' 2))
  $rb2 = ReqBill $W[1] $sl.id; $new = Bill $rb2.data.id
  Check 'L31 after withdraw: coffee added, new bill shows the higher total' ((Ok $ad2) -and [decimal]$new.grandTotal -gt [decimal]$old.grandTotal) "old=$($old.grandTotal) new=$($new.grandTotal) $($ad2.msg)"
  $p = PayFull $C1 $new.id $cash
  Check 'L32 new total paid' (Ok $p) $p.msg
} else {
  Check 'L30 bill stays payable at its own (unchanged) total' (Ok $pOld) "code=$($pOld.code) $($pOld.msg)"
  $sup = Api $W[1] Post "/api/orders/$($sl.id)/supplemental" @{ items = @((L 'B0911' 2)) } (K)
  Check 'L31 paid order: extra coffee goes on a supplemental order' (Ok $sup) "code=$($sup.code) $($sup.msg)"
  if (Ok $sup) { Cook $sup.data 'serve'; $rb2 = ReqBill $W[1] $sup.data.id; $p = PayFull $C1 $rb2.data.id $cash; Check 'L32 supplemental paid' (Ok $p) $p.msg }
}

# Two cashiers reach for the same bill.
$t9 = FreeTable 4
$r = NewOrder $W[2] @{ tableId = $t9.id; guestCount = 3; chairNumbers = @(1, 2, 3); items = @((L 'B0303' 3), (L 'B0904' 3)) }
$dc = $r.data; Cook $dc 'serve'
$rb = ReqBill $W[2] $dc.id; $bc = Bill $rb.data.id
$k1c = Api $C1 Post "/api/billing/$($bc.id)/claim" @{ override = $false }
$k2c = Api $C2 Post "/api/billing/$($bc.id)/claim" @{ override = $false }
Check 'L33 second cashier is told the bill is open at till 1' ((Ok $k1c) -and -not (Ok $k2c)) "c1=$($k1c.code) c2=$($k2c.code) $($k2c.msg)"
$rv = (Bill $bc.id).rowVersion; $amt = [decimal]$bc.grandTotal
$res = Par @(@{ tok = $C1; method = 'Post'; path = "/api/billing/$($bc.id)/payments"; key = (K); op = 'payment.concurrent'; body = @{ paymentMethodId = $cash; amount = $amt; tendered = $amt; rowVersion = $rv } }, @{ tok = $C2; method = 'Post'; path = "/api/billing/$($bc.id)/payments"; key = (K); op = 'payment.concurrent'; body = @{ paymentMethodId = $upi; amount = $amt; reference = 'UPI-RACE'; rowVersion = $rv } })
[void]$billIds.Add([int]$bc.id)
$bcx = Bill $bc.id
Check 'L34 both cashiers press Pay at once: exactly one payment, no double collection' (@($res | Where-Object { $_.code -in 200, 201 }).Count -eq 1 -and @($bcx.payments | Where-Object { -not $_.refundOfPaymentId }).Count -eq 1 -and [decimal]$bcx.paidAmount -eq $amt) "codes=$(($res | ForEach-Object code) -join ',') payments=$(@($bcx.payments).Count) paid=$($bcx.paidAmount) loser=$(($res | Where-Object { $_.code -notin 200, 201 }).msg)"

# Lost response: the same payment request sent again.
$t10 = FreeTable 2
$r = NewOrder $W[3] @{ tableId = $t10.id; guestCount = 1; chairNumbers = @(1); items = @((L 'B0103' 1)) }
$lr = $r.data; Cook $lr 'serve'
$rb = ReqBill $W[3] $lr.id; $bl = Bill $rb.data.id
$cl = Api $C2 Post "/api/billing/$($bl.id)/claim" @{ override = $false }
$pk = K; $body = @{ paymentMethodId = $upi; amount = [decimal]$bl.grandTotal; reference = 'UPI-LOST-1'; rowVersion = $cl.data.rowVersion }
$q1 = Api $C2 Post "/api/billing/$($bl.id)/payments" $body $pk 'payment'; $q2 = Api $C2 Post "/api/billing/$($bl.id)/payments" $body $pk 'payment'
[void]$billIds.Add([int]$bl.id)
$blx = Bill $bl.id
Check 'L35 lost response retried with the same key: one payment' ((Ok $q1) -and @($blx.payments).Count -eq 1 -and $blx.status -eq 'Settled') "codes=$($q1.code)/$($q2.code) payments=$(@($blx.payments).Count) $($q1.msg)"

# Double tap on Send (same key, concurrent).
$t11 = FreeTable 2
$dk = K; $ob = @{ orderType = 'DineIn'; submit = $true; tableId = $t11.id; guestCount = 2; chairNumbers = @(1, 2); items = @((L 'B0104' 2)) }
$res = Par @(@{ tok = $W[4]; method = 'Post'; path = '/api/orders'; key = $dk; body = $ob; op = 'order.submit.concurrent' }, @{ tok = $W[4]; method = 'Post'; path = '/api/orders'; key = $dk; body = $ob; op = 'order.submit.concurrent' })
$ids = @($res | Where-Object { $_.code -in 200, 201 } | ForEach-Object { $_.data.id } | Select-Object -Unique)
$byKey = (Api $W[4] Get "/api/orders/by-key/$dk").data
$onTable = @((Tbl $t11.code $W[4]).chairs | Where-Object { $_.activeOrderId } | ForEach-Object activeOrderId | Select-Object -Unique)
Check 'L36 double tap on Send: one order, one KOT' ($ids.Count -le 1 -and $onTable.Count -eq 1 -and @($byKey.tickets).Count -eq 1) "codes=$(($res | ForEach-Object code) -join ',') ids=$($ids -join ',') onTable=$($onTable -join ',') $(($res | ForEach-Object msg) -join ' / ')"

# ======================================================================= EVENING ========================================
Phase 'EVENING'
$t6s = FreeTable 6
$gs = @()
for ($g = 0; $g -lt 3; $g++) { $r = NewOrder $W[$g + 4] @{ tableId = $t6s.id; guestCount = 2; chairNumbers = @(($g * 2 + 1), ($g * 2 + 2)); items = @((L ('B08{0:00}' -f ($g + 5)) 2), (L ('B10{0:00}' -f ($g + 1)) 2)) }; if (-not (Ok $r)) { Note "E1 group $g $($r.code) $($r.msg)" }; $gs += $r.data }
Check 'E1 three groups share a 6-seat table (letters A/B/C)' (@($gs | Where-Object { $_.id }).Count -eq 3 -and @($gs | ForEach-Object billLetter | Select-Object -Unique).Count -eq 3) "letters=$(($gs | ForEach-Object billLetter) -join ',') $(ChairStr $t6s.code)"
Cook (Order $gs[1].id) 'pickup' $W[5]
$rb = ReqBill $W[5] $gs[1].id; $p = PayFull $C2 $rb.data.id $cash
$dp = Api $W[5] Post "/api/orders/$($gs[1].id)/departed"
Check 'E2 middle group pays and leaves; others keep their chairs' ((Ok $p) -and (Ok $dp) -and (ChairStr $t6s.code) -match '3:Free' -and (ChairStr $t6s.code) -match '1:Occupied' -and (ChairStr $t6s.code) -match '5:Occupied') "$(ChairStr $t6s.code) $($dp.msg)"
$r = NewOrder $W[6] @{ tableId = $t6s.id; guestCount = 2; chairNumbers = @(3, 4); items = @((L 'B0910' 2)) }
Check 'E3 a new group takes the freed chairs 3-4' ((Ok $r) -and $r.data.billLetter) "letter=$($r.data.billLetter) $(ChairStr $t6s.code) $($r.msg)"
$gs += $r.data

# Refund after payment (cash) with manager approval.
$t12 = FreeTable 2
$r = NewOrder $W[1] @{ tableId = $t12.id; guestCount = 2; chairNumbers = @(1, 2); items = @((L 'B0204' 2), (L 'B0905' 2)) }
$rfO = $r.data; Cook $rfO 'serve'
$rb = ReqBill $W[1] $rfO.id; $p = PayFull $C1 $rb.data.id $cash
$brf = Bill $rb.data.id; $pay = @($brf.payments)[0]
$xBefore = (Api $C1 Get "/api/shifts/$($s1.id)/x-report").data.shift
$rf1 = Api $C1 Post "/api/billing/$($brf.id)/refunds" @{ paymentId = $pay.id; amount = 50; reason = 'cold coffee, part refund'; rowVersion = $brf.rowVersion } (K)
if (-not (Ok $rf1)) { Note "refund by cashier alone: $($rf1.code) $($rf1.msg)"; $rf1 = Api $C1 Post "/api/billing/$($brf.id)/refunds" @{ paymentId = $pay.id; amount = 50; reason = 'cold coffee, part refund'; approval = $approval; rowVersion = (Bill $brf.id).rowVersion } (K) }
$brf2 = Bill $brf.id; $xAfter = (Api $C1 Get "/api/shifts/$($s1.id)/x-report").data.shift
Check 'E4 Rs50 cash refund recorded, drawer expectation drops by 50' ((Ok $rf1) -and [decimal]$brf2.refundedAmount -eq 50 -and ([decimal]$xBefore.expectedCash - [decimal]$xAfter.expectedCash) -eq 50) "refunded=$($brf2.refundedAmount) drawer $($xBefore.expectedCash)->$($xAfter.expectedCash) $($rf1.msg)"

# Busy volume: tables turning over, add-ons, takeaways, all payment methods.
$rnd = New-Object Random 1207
$codes = @($byCode.Keys | Where-Object { $_ -like 'B[0-9]*' -and @($byCode[$_].portions).Count -le 1 -and $byCode[$_].isAvailable -and @($byCode[$_].modifierGroupIds).Count -eq 0 })
$volOk = 0; $volFail = 0
for ($v = 0; $v -lt $VolumeOrders; $v++) {
  $wi = 1 + ($v % 6); $wt = $W[$wi]
  $lines = @(1..(1 + $rnd.Next(4)) | ForEach-Object { L $codes[$rnd.Next($codes.Count)] (1 + $rnd.Next(3)) })
  $isTk = ($v % 5 -eq 4)
  if ($isTk) { foreach ($ln in $lines) { $ln.isParcel = $true }; $r = NewOrder $C2 @{ orderType = 'Takeaway'; guestCount = 1; customerName = "Walk-in $v"; items = $lines } }
  else {
    $tv = Tables $wt | Where-Object { $_.capacity -ge 2 -and $_.status -eq 'Available' -and -not $_.tableGroupId -and @($_.chairs | Where-Object status -ne 'Free').Count -eq 0 } | Select-Object -First 1
    if (-not $tv) { Note "volume: no free table at order $v"; break }
    $r = NewOrder $wt @{ tableId = $tv.id; guestCount = 2; chairNumbers = @(1, 2); items = $lines }
  }
  if (-not (Ok $r)) { $volFail++; Note "volume order $v failed: $($r.code) $($r.msg)"; continue }
  $o = $r.data
  if ($v % 3 -eq 0 -and -not $isTk) { $null = AddOn $wt $o.id @((L $codes[$rnd.Next($codes.Count)] 1)) }
  $o = Order $o.id
  if ($isTk) { Cook $o 'handover' } else { Cook $o 'pickup' $wt }
  $rb = ReqBill $(if ($isTk) { $C2 } else { $wt }) $o.id
  if (-not (Ok $rb)) { $volFail++; Note "volume bill $v failed: $($rb.code) $($rb.msg)"; continue }
  $ctok = if ($v % 2 -eq 0) { $C1 } else { $C2 }
  switch ($v % 4) {
    0 { $p = PayFull $ctok $rb.data.id $cash }
    1 { $p = PayFull $ctok $rb.data.id $upi }
    2 { $p = PayFull $ctok $rb.data.id $card }
    3 { $bb = Bill $rb.data.id; $half = [math]::Floor([decimal]$bb.grandTotal / 2); $null = Pay $ctok $bb.id $upi $half; $p = PayFull $ctok $bb.id $cash }
  }
  if (-not (Ok $p)) { $volFail++; Note "volume pay $v failed: $($p.code) $($p.msg)"; continue }
  if (-not $isTk) { $dp = Api $wt Post "/api/orders/$($o.id)/departed" $null $null 'order.departed'; if (-not (Ok $dp)) { Note "volume depart $v failed: $($dp.code) $($dp.msg)" } }
  $volOk++
}
Check "E5 evening volume: $VolumeOrders orders served, billed, paid, departed" ($volFail -eq 0 -and $volOk -ge [math]::Min($VolumeOrders, 20)) "ok=$volOk fail=$volFail"

# ======================================================================= CLOSING ========================================
Phase 'CLOSING (finish service, settle, reconcile)'
# Finish every order still open: kitchen serves, bill, pay, guests leave.
$closeFail = 0
for ($pass = 0; $pass -lt 2; $pass++) {
  $act = @((Api $M Get '/api/orders/active').data)
  if ($act.Count -eq 1 -and $act[0].items) { $act = @($act[0].items) }
  foreach ($a in $act) {
    $oid = if ($a.orderId) { $a.orderId } else { $a.id }
    $o = Order $oid
    if (-not $o -or $o.status -in 'Cancelled', 'Completed') { continue }
    if ($o.status -eq 'Draft') { $null = Api $M Post "/api/orders/$oid/submit" $null (K); $o = Order $oid }
    foreach ($t in (OpenTickets $o)) { $null = Api $K2 Post "/api/kitchen/orders/$($t.id)/accept"; $null = Api $K2 Post "/api/kitchen/orders/$($t.id)/ready"; $sv = Api $K2 Post "/api/kitchen/orders/$($t.id)/serve"; if (-not (Ok $sv)) { $sv = Api $C1 Post "/api/kitchen/orders/$($t.id)/handover" @{ collectedBy = 'customer' } } }
    $o = Order $oid
    if ($o.status -notin 'Paid', 'Completed') {
      $bid = if ($o.bill) { $o.bill.id } else { $null }
      if (-not $bid -or $o.bill.status -eq 'Voided') { $rb = ReqBill $M $oid; $bid = $rb.data.id; if (-not (Ok $rb)) { Note "close: bill for #$($o.orderNumber) $($rb.code) $($rb.msg)" } }
      $bb = Bill $bid
      if ($bb -and $bb.status -ne 'Settled' -and [decimal]$bb.balanceDue -gt 0) { $p = PayFull $C2 $bid $(if ($oid % 2) { $cash } else { $upi }); if (-not (Ok $p)) { $closeFail++; Note "close: pay #$($o.orderNumber) bill $bid $($p.code) $($p.msg)" } }
    }
    if ($o.orderType -eq 'DineIn') { $dp = Api $M Post "/api/orders/$oid/departed"; if (-not (Ok $dp) -and $pass -eq 1) { Note "close: departed #$($o.orderNumber) $($dp.code) $($dp.msg)" } }
  }
}
$pending = @((Api $C1 Get '/api/billing/pending').data)
foreach ($pb in $pending) { $bid = if ($pb.id) { $pb.id } else { $pb.billId }; $bb = Bill $bid; if ($bb.status -ne 'Settled' -and [decimal]$bb.balanceDue -gt 0) { $p = PayFull $C1 $bid $cash; if (-not (Ok $p)) { $closeFail++; Note "close: pending bill $bid $($p.code) $($p.msg)" } } }
# Day End must list paid guests nobody marked Departed (SEATED_GUESTS) before the manager clears them.
$preSeated = @((Api $M Get '/api/day-end/precheck').data.blockingItems | Where-Object code -eq 'SEATED_GUESTS')
$seatedChairs = @(Tables $M | ForEach-Object { $_.chairs } | Where-Object { $_.status -eq 'PaidSeated' })
Check 'C0 day-end precheck lists paid guests still seated' (($seatedChairs.Count -eq 0) -or ($preSeated.Count -eq 1 -and [int]$preSeated[0].count -ge 1)) "paidSeated chairs=$($seatedChairs.Count) item=$(@($preSeated.details | Select-Object -First 3) -join ' / ')"
foreach ($oid in @(Tables $M | ForEach-Object { $_.chairs } | Where-Object { $_.status -ne 'Free' -and $_.activeOrderId } | ForEach-Object activeOrderId | Select-Object -Unique)) {
  $dp = Api $M Post "/api/orders/$oid/departed"; if (-not (Ok $dp)) { Note "close: departed order id $oid $($dp.code) $($dp.msg)" }
}
$occupied = @(Tables $M | ForEach-Object { $_.chairs } | Where-Object { $_.status -ne 'Free' })
$openKds = @((Api $K1 Get '/api/kitchen/orders').data)
Check 'C1 end of service: no occupied chairs, no open bills' ($occupied.Count -eq 0 -and @((Api $C1 Get '/api/billing/pending').data).Count -eq 0 -and $closeFail -eq 0) "occupied=$($occupied.Count) [$(($occupied | Select-Object -First 6 | ForEach-Object { "$($_.tableCode)-$($_.number):$($_.status)" }) -join ' ')] closeFail=$closeFail"

# ---- Reports timed as the manager uses them.
$today = (Get-Date).ToString('yyyy-MM-dd')
foreach ($rp in 'dashboard', 'sales/daily', 'sales/hourly', 'sales/items', 'sales/categories', 'payments', 'cancellations', 'discounts', 'taxes', 'staff/waiters', 'kitchen', 'outstanding') {
  $r = Api $M Get "/api/reports/$($rp)?from=$today&to=$today" $null $null 'report'
  if (-not (Ok $r)) { Note "report $rp $($r.code) $($r.msg)" }
}
$sw = [Diagnostics.Stopwatch]::StartNew()
try { $null = Invoke-WebRequest -UseBasicParsing -Uri "$base/api/reports/sales/items?from=$today&to=$today&format=xlsx" -Headers @{ Authorization = "Bearer $M" }; Rec 'report.xlsx' $sw.ElapsedMilliseconds } catch { Note "xlsx export failed: $($_.Exception.Message)" }

# ---- Bill arithmetic and the payment ledger, from every bill closed today.
function Money([decimal]$x) { [math]::Round($x, 2, [MidpointRounding]::AwayFromZero) }
$closed = @((Api $M Get "/api/billing/closed?date=$today").data)
if ($closed.Count -eq 1 -and $closed[0].items -and -not $closed[0].billNumber) { $closed = @($closed[0].items) }
foreach ($c in $closed) { [void]$billIds.Add([int]$(if ($c.id) { $c.id } else { $c.billId })) }
$ledger = @{}; $ledgerRef = @{}; $mathBad = @(); $billCount = 0; $grandSum = 0; $settled = 0
foreach ($id in $billIds) {
  $b = Bill $id $M; if (-not $b) { continue }; $billCount++
  $lineSub = 0; $lineTax = 0
  foreach ($i in @($b.items)) {
    $exp = Money ((([decimal]$i.unitPrice + [decimal]$i.modifiersAmount) * [int]$i.quantity) + $(if ($i.packagingPerLine) { [decimal]$i.packagingCharge } else { 0 }))
    if ($exp -ne [decimal]$i.lineSubtotal) { $mathBad += "bill $($b.billNumber) line '$($i.itemName)' $($i.quantity)x$($i.unitPrice)+pack$($i.packagingCharge) expected $exp got $($i.lineSubtotal)" }
    $lineSub += [decimal]$i.lineSubtotal; $lineTax += [decimal]$i.taxAmount
  }
  $taxable = [decimal]$b.subtotal - [decimal]$b.discountAmount - [decimal]$b.itemDiscountAmount
  if ($lineSub -ne [decimal]$b.subtotal) { $mathBad += "bill $($b.billNumber) subtotal $($b.subtotal) != sum(lines) $lineSub" }
  if (([decimal]$b.foodSubtotal + [decimal]$b.parcelCharges) -ne [decimal]$b.subtotal) { $mathBad += "bill $($b.billNumber) food $($b.foodSubtotal) + parcel $($b.parcelCharges) != subtotal $($b.subtotal)" }
  if ($taxable -ne [decimal]$b.taxableAmount) { $mathBad += "bill $($b.billNumber) taxable $($b.taxableAmount) != subtotal-discounts $taxable" }
  if ($lineTax -ne [decimal]$b.taxAmount) { $mathBad += "bill $($b.billNumber) tax $($b.taxAmount) != sum(line tax) $lineTax" }
  if (([decimal]$b.taxableAmount + [decimal]$b.taxAmount + [decimal]$b.roundOff) -ne [decimal]$b.grandTotal -or [math]::Abs([decimal]$b.roundOff) -gt 0.5) { $mathBad += "bill $($b.billNumber) grand $($b.grandTotal) != taxable+tax+roundoff ($($b.taxableAmount)+$($b.taxAmount)+$($b.roundOff))" }
  $col = 0; $ref = 0
  foreach ($p in @($b.payments)) {
    $mc = "$($p.methodCode)".ToUpper()
    if ($p.refundOfPaymentId -or $p.isReversal) { $ref += [math]::Abs([decimal]$p.amount); $ledgerRef[$mc] = [decimal]$ledgerRef[$mc] + [math]::Abs([decimal]$p.amount) }
    elseif ("$($p.status)" -in 'Completed', 'Refunded') { $col += [decimal]$p.amount; $ledger[$mc] = [decimal]$ledger[$mc] + [decimal]$p.amount }
  }
  if ($b.status -eq 'Settled') { $settled++; $grandSum += [decimal]$b.grandTotal; if ($col -ne [decimal]$b.grandTotal) { $mathBad += "bill $($b.billNumber) settled at $($b.grandTotal) but collections $col" } }
  if ($b.status -eq 'Voided' -and $col -gt 0) { $mathBad += "bill $($b.billNumber) voided with collections $col" }
}
Check "R1 bill arithmetic holds on all $billCount bills (lines, parcel, discount, GST, round-off, paid = total)" ($mathBad.Count -eq 0) "settled=$settled sumGrand=$grandSum issues=$($mathBad.Count) $(($mathBad | Select-Object -First 5) -join ' || ')"
$ledgerStr = ($ledger.Keys | Sort-Object | ForEach-Object { "$_=$($ledger[$_])" }) -join ' '
$refStr = ($ledgerRef.Keys | Sort-Object | ForEach-Object { "$_=$($ledgerRef[$_])" }) -join ' '
Note "ledger from bills: collections $ledgerStr | refunds $refStr"

$rep = @((Api $M Get "/api/reports/payments?from=$today&to=$today").data)
$repBad = @()
foreach ($mc in $ledger.Keys) {
  $row = $rep | Where-Object { "$($_.method)".ToUpper() -eq $mc -or ($methods | Where-Object { $_.code -eq $mc }).name -eq $_.method } | Select-Object -First 1
  if (-not $row -or [decimal]$row.amount -ne [decimal]$ledger[$mc] -or [decimal]$row.refundAmount -ne [decimal]$ledgerRef[$mc]) { $repBad += "$mc ledger $($ledger[$mc])/-$($ledgerRef[$mc]) report $($row.amount)/-$($row.refundAmount)" }
}
Check 'R2 payments report per method == ledger of bills (collections and refunds)' ($repBad.Count -eq 0) "report=$(($rep | ForEach-Object { "$($_.method)=$($_.amount)/-$($_.refundAmount)" }) -join ' ') $($repBad -join '; ')"

$x1 = (Api $C1 Get "/api/shifts/$($s1.id)/x-report").data.shift; $x2 = (Api $C2 Get "/api/shifts/$($s2.id)/x-report").data.shift
$xs = @($x1, $x2)
$xCash = [decimal]$x1.cashCollections + [decimal]$x2.cashCollections; $xUpi = [decimal]$x1.upiCollections + [decimal]$x2.upiCollections; $xCard = [decimal]$x1.cardCollections + [decimal]$x2.cardCollections
$xCashRef = [decimal]$x1.cashRefunds + [decimal]$x2.cashRefunds
Check 'R3 two tills (X-reports) together == ledger: cash, UPI, card, cash refunds' ($xCash -eq [decimal]$ledger['CASH'] -and $xUpi -eq [decimal]$ledger['UPI'] -and $xCard -eq [decimal]$ledger['CARD'] -and $xCashRef -eq [decimal]$ledgerRef['CASH']) "X cash=$xCash upi=$xUpi card=$xCard cashRefunds=$xCashRef | ledger cash=$($ledger['CASH']) upi=$($ledger['UPI']) card=$($ledger['CARD']) cashRefunds=$($ledgerRef['CASH'])"
foreach ($x in $xs) {
  $exp = [decimal]$x.floatAmount + [decimal]$x.cashCollections - [decimal]$x.cashRefunds + [decimal]$x.payIns - [decimal]$x.payOuts
  Check "R4 till $($x.deviceName): drawer expects float + cash in - cash refunds only (UPI/card excluded)" ([decimal]$x.expectedCash -eq $exp) "float=$($x.floatAmount) cash=$($x.cashCollections) refunds=$($x.cashRefunds) upi=$($x.upiCollections) card=$($x.cardCollections) expectedCash=$($x.expectedCash) computed=$exp"
}

# ---- Day end: precheck, close both tills with an exact count, close the day.
$pre = (Api $M Get '/api/day-end/precheck').data
Note "day-end precheck $($pre.businessDay): blockers=$((@($pre.blockingItems) | ForEach-Object { "$($_.code)($($_.count)): $(@($_.details | Select-Object -First 3) -join ' / ')" }) -join ' | ')"
function CountsFor([decimal]$amount) {
  $rem = $amount; $out = @()
  foreach ($d in ($den | Where-Object isActive | Sort-Object { [decimal]$_.value } -Descending)) { $q = [math]::Floor($rem / [decimal]$d.value); if ($q -gt 0) { $out += @{ denominationId = $d.id; quantity = [int]$q }; $rem -= $q * [decimal]$d.value } }
  if ($rem -ne 0) { Note "count: Rs$rem cannot be made from the denominations" }
  , $out
}
if ($RunDayEnd) {
  foreach ($pair in @(@($C1, $s1), @($C2, $s2))) {
    $tok = $pair[0]; $sh = (Api $tok Get "/api/shifts/$($pair[1].id)/x-report").data.shift
    $cl = Api $tok Post "/api/shifts/$($pair[1].id)/close" @{ counts = (CountsFor ([decimal]$sh.expectedCash)); upiReconciledAmount = [decimal]$sh.netUpi; cardReconciledAmount = [decimal]$sh.netCard; rowVersion = $sh.rowVersion }
    $after = (Api $tok Get "/api/shifts/$($pair[1].id)/x-report").data.shift
    Check "R5 till $($sh.deviceName) closed with an exact count (variance 0)" ((Ok $cl) -and [decimal]$after.variance -eq 0) "expected=$($sh.expectedCash) counted=$($after.countedCash) variance=$($after.variance) $($cl.msg)"
  }
  $pre = (Api $M Get '/api/day-end/precheck').data
  $blk = @($pre.blockingItems)
  Check 'R6 day-end precheck has no blockers after service' ($blk.Count -eq 0) "$(($blk | ForEach-Object { "$($_.code)($($_.count)): $(@($_.details | Select-Object -First 3) -join ' / ')" }) -join ' | ')"
  $de = Api $M Post '/api/day-end' @{ businessDay = $pre.businessDay } $null 'dayend'
  if (-not (Ok $de)) { $de = Api $AD Post '/api/day-end' @{ businessDay = $pre.businessDay } $null 'dayend' }
  $sum = $de.data.summary
  $deBad = @(); foreach ($row in @($sum.payments)) { $mc = (($methods | Where-Object { $_.name -eq $row.method -or $_.code -eq $row.method }).code); if (-not $mc) { $mc = "$($row.method)".ToUpper() }; if ([decimal]$row.amount -ne [decimal]$ledger[$mc] -or [decimal]$row.refundAmount -ne [decimal]$ledgerRef[$mc]) { $deBad += "$($row.method) dayend $($row.amount)/-$($row.refundAmount) ledger $($ledger[$mc])/-$($ledgerRef[$mc])" } }
  Check 'R7 day closed; day-end summary payments == ledger' ((Ok $de) -and $deBad.Count -eq 0) "bills=$($sum.bills) gross=$($sum.grossSales) disc=$($sum.discounts) tax=$($sum.tax) refunds=$($sum.refunds) net=$($sum.netSales) variance=$($sum.cashVariance) $($deBad -join '; ') $($de.msg)"
  Note "day-end reconciliation: $($sum.reconciliation | ConvertTo-Json -Compress)"
}

# ======================================================================= RESULTS ========================================
Phase 'LATENCY (client-observed through PowerShell, includes ~10-30 ms PowerShell overhead; localhost)'
$targets = @{ 'table.refresh' = 500; 'order.submit' = 750; 'order.submit.concurrent' = 750; 'order.addon' = 750; 'payment' = 1000; 'payment.concurrent' = 1000; 'report' = 2000; 'report.xlsx' = 2000; 'kitchen.accept' = 500; 'kitchen.ready' = 500; 'kitchen.pickup' = 500; 'bill.request' = 1000; 'bill.claim' = 1000; 'order.departed' = 500; 'menu.create' = 1000; 'login' = 1000; 'dayend' = 30000 }
function Pct($list, $p) { $s = @($list | Sort-Object); $s[[math]::Min($s.Count - 1, [math]::Ceiling($p / 100 * $s.Count) - 1)] }
$results.Add(('{0,-26} {1,5} {2,8} {3,8} {4,8} {5,8}  {6}' -f 'operation', 'n', 'p50 ms', 'p95 ms', 'max ms', 'target', 'verdict'))
foreach ($op in ($lat.Keys | Sort-Object)) {
  $l = $lat[$op]; $p95 = Pct $l 95; $t = $targets[$op]
  $results.Add(('{0,-26} {1,5} {2,8} {3,8} {4,8} {5,8}  {6}' -f $op, $l.Count, (Pct $l 50), $p95, ($l | Measure-Object -Maximum).Maximum, $t, $(if (-not $t) { '' } elseif ($p95 -le $t) { 'OK' } else { 'OVER' })))
}
if ($script:loginWaits) { Note "sign-in rate limit (10/IP/min) made this single-host script wait $($script:loginWaits) s in total" }

$results.Add(''); $results.Add("PASS: $(@($results | Where-Object { $_ -like 'PASS*' }).Count)  FAIL: $(@($results | Where-Object { $_ -like 'FAIL*' }).Count)")
$header = "HotelPOS busy-day simulation $run against $base (menu items=$(@($menu.items).Count), tables=$(@($existing).Count), volume=$VolumeOrders)"
New-Item -ItemType Directory -Force (Split-Path $OutFile) | Out-Null
@($header) + $results | Set-Content -Path $OutFile -Encoding UTF8
Write-Host "`n$($results[-1])  -> $OutFile"
