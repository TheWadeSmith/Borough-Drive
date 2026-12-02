# Borough Drive — Economy and Progression Plan (Phases 1–3)

Baseline: ALPHA 1.23.3, `main` `5ac57af`. All money is integer **cents** (`CareerAccount.balance`), shown with `CareerAccount.Cash`. **✔ Decided** marks a choice Wade approved on 2026-11-30 (the recommended option in each case).

**Modes (✔ Decided 2026-11-30).** These terms are used throughout.

| Mode | Economy | Chapters | Apps | Repair (R) | Cheats: spawn, model change, tuning beyond owned upgrades, super speed, immunity, teleport |
|---|---|---|---|---|---|
| **Campaign** | Yes | Yes | Unlocked by tier (§4) | Roadside at 1.5× shop price | No |
| **Free play** (today's Missions session, any area) | Yes | No | All, rides included | Roadside at 1.5× shop price | No |
| **Sandbox** | No | No | — | Free and instant | Yes |

## 0. What the code does today

| Item | Current rule (source) |
|---|---|
| Base pay | food `310 + 1.12·m` ¢, ride `390 + 1.12·m` ¢, m = route metres 35–2000 (`DriverCareer.Offers`) |
| Estimate | `65 + (m + approach)/6` s, so the budget is 6 m/s plus 65 s for handling. The clock starts at **accept** (`TickJobs`). |
| Speed bonus | `base·0.60·clamp01(1 − eligible/estimate)` (`CareerJob.Bonus`) |
| Stars | wreck 0 · early exit or `rough` (Δv ≥ 5 m/s while carrying a rider) 2 · >1.25× estimate 3 · late or wrong curb 4 · otherwise 5 |
| Tip | `pay · (0.30 premium / 0.09 budget) · stars/5`. P(premium) = `lerp(.12,.78,(rating−1)/4)`. Rating = mean of the last 6 reviews, starting at 4.0. |
| Fines | Warning $0, minor $25, severity ≥ 2 (pursuit) $65 (`DriverCareer.Police.Resolve`) |
| Shift | 9 AM–5 AM at 0.5 game-min per real second, so **40 real minutes per shift**. Balance carries over; `Morning()` advances the day. |
| Repair | **Free and instant** (R / Y, `DriveCar.Repair`). Collision loss is `0.205·(Δv² − 6.25)` condition points: 5 m/s ≈ 4, 10 m/s ≈ 19, 15 m/s ≈ 45. |
| Tuning | 5 settings × levels 0–4, stock 2, factor `1 + (L−2)·0.1` (80–120%), free sliders saved in PlayerPrefs per model |
| Frederick | 26 restaurants, 120 houses and 220 curbs on a 1200 × 960 m map (`player.log`, Dispatch focus QA) |

**Measured baseline.** `L:\Borough Drive QA` has no shift receipts: only build receipts and logs, plus the career-map count above. The baseline below is therefore **computed** from the live formulas. It assumes a typical Frederick trip of 750 m, a 400 m approach (the best of 3 offers), and 20–25 s on the board and at the curb per job. That gives an estimate of about 257 s and base pay of about $11.90 (food and ride averaged). An instrumented run must confirm it (scenario A1).

| Profile | Effective speed | Cycle | Jobs per shift | Bonus | Avg ★ / rating | Tip | Fines | **Net per shift today** |
|---|---|---|---|---|---|---|---|---|
| Careful | 6.5 m/s, clean | 247 s | 9.7 | 8% | 5.0 / 4.9 | 25% | 0 | **≈ $154** |
| Average | 8.5 m/s, 1 bump in 10 jobs | 200 s | 12 | 19% | 4.5 / 4.5 | 21% | ~$12 | **≈ $188** |
| Reckless | 12 m/s, rough on ⅓ of rides | 146 s* | 16.4 | 31% | 4.1 / 3.8 | 17% | ~$90 | **≈ $200** (and rising with more jobs) |

\*Includes about 3 min lost to stops and pursuits. **Finding:** with free repair, reckless driving is the most profitable style today. Phase 3 costs must reverse that (see §2, A3).

## 1. Earnings model (Phases 1–2)

Keep the existing formulas unchanged; they already reward fast pickup and delivery. Add these:

| Lever | Rule |
|---|---|
| Job types | Food `310 + 1.12·m`. Package `450 + 1.25·m`, ×1.4 if fragile and ×0.9 if sturdy. Ride `390 + 1.12·m`. Premium ride ×1.5 base (Pro tier). |
| Speed bonus | Unchanged: up to 60% of base. A package's bonus is multiplied by cargo condition (below). |
| Stack | Food stacks 2 (current). Packages stack 3 at Pro. Within one pickup cluster (< 200 m), each extra order pays +10% base. |
| Tips | Unchanged formula. Tips are zeroed when cargo condition < 70%. |
| Reviews | Unchanged star rules. Add cargo: < 90% → max 4★ ("Box was dented"), < 70% → 2★ ("Items arrived damaged"). |

**Cargo condition (packages and food; ✔ Decided: food uses the meter at standard fragility, as a spill).**
- Each item starts at 100%.
- On every impact of the carrying vehicle with Δv ≥ `CargoForgiveDv` (3.5 m/s, the existing career threshold, so light scrapes are free), the item loses `k·(Δv² − 3.5²)` percentage points. k is **fragile 1.2**, **standard 0.6**, **sturdy 0.3**.
- So a 5 m/s bump costs fragile 15, standard 8 and sturdy 4. A 10 m/s crash costs fragile 100 (destroyed), standard 53 and sturdy 26.
- The damage is permanent. The meter is shown on the phone (sibling chat).
- Hit by another car while standstill: no loss to rating, but cargo still takes physical damage at half rate.
- Payout: base and bonus × `clamp01((cond − 20)/70)`, so the pay is full at ≥ 90% and $0 at ≤ 20%. A destroyed item posts the entry with a 0★ review.

**Target net per shift, Phase 3 (before bills):** careful ≈ $160, average ≈ $195, reckless ≈ $110 after repairs, cargo and fines (scenario A3).

## 2. Costs (Phase 3)

**Weekly bills.** A week is 7 career days. Bills are charged in `Morning()` when `day % 7 == 1` (days 8, 15, …). Day 7's receipt shows "Bills due tomorrow". ✔ Decided: 7-shift week (about 4.7 real hours).

| Bill | Amount per week | Notes |
|---|---|---|
| Rent | Room $200 / **Apartment $300 (start)** / House $500 | Sets the home-base tier (§5) |
| Insurance | None $0 / **Basic $90 (start)** / Full $160 | +10% per claim over $200 in the last 4 weeks, capped at +50% |
| Car payment | **$150** for 12 weeks on the financed starter car (✔ Decided); dealer cars per formula below | Charged only while a loan exists |
| **Start total** | **$540 per week** | Opening balance $150 |

**Repair pricing.** The cost is `RepairPerPoint · (100 − Condition)` plus `$35 per flat tire`. A wreck (burned out, `WreckState`) costs a flat $600.

| Damage level | Condition | Shop price | Basic (50% after $50) | Full (85% after $25) |
|---|---|---|---|---|
| Scuffed | 90–99 | ≤ $25 | ≤ $25 | ≤ $25 |
| Dented | 60–89 | $28–100 | $28–75 | $25–36 |
| Heavy | 1–59 | $103–248 | $76–149 | $37–60 |
| Disabled | 0 | $250 + tow | $150 + tow | $59 + tow |
| Wrecked | burned | $600 + tow | $325 + tow | $111 + tow |

- The shop price is $2.50 per condition point.
- In Campaign and Free play, R becomes **roadside repair at 1.5× the shop price** (✔ Decided 2026-11-30). R is free only in Sandbox.
- R repairs only a car that still runs (✔ Applied 2026-11-30). A disabled or wrecked car in Campaign or Free play must be towed; until the phone's Tow app ships, the disabled-car prompt performs the tow.
- Insurance never applies to cargo.

**Tow, police and EMS charges** (posted as `CareerEntry.fine` with a clear `label`):

| Event | Charge |
|---|---|
| Tow (disabled or wrecked) to the nearest repair shop | $40 within 500 m, otherwise $75. Full insurance covers it. |
| Citation: minor / pursuit (existing) | $25 / $65 |
| Arrest → impound | $250 + $75 tow; the car is released next morning |
| Failure to yield to an EMS unit (Phase 4) | $90 |
| EMS response fee for a pedestrian the driver injured | $150, charged once when EMS is dispatched, whoever calls |
| Injury-collision citation, only if police resolve the case (existing case flow) | $200 |
| **Missed EMS call** (✔ Decided 2026-11-30; it **replaces** the earlier "leaving the scene" charge, as one offense) | $300, −20 reputation points and an **EMS downgrade** (§4) |
| Player hospitalised on foot | $120 medical bill (Full insurance pays 50%) |

**Dealership.** Classes, until the real `CityFleet` models are assigned (open question):

| Class | Price | Best for |
|---|---|---|
| Starter beater | given | — |
| Compact | $4,000 | — |
| Sedan | $7,500 | Comfortable rides, ★ |
| Van | $9,000 | Packages: stack 4 |
| Sport | $14,000 | Base torque at 110% |

**Financing:**
- 20% down.
- Weekly payment = `price · 1.10 / 20` for 20 weeks. For example, the Sedan costs $412 per week.
- Requires the Driver tier and no debt.

**Trade-in:**
- `price · 0.75 · (0.5 + 0.5·Condition/100) + upgrade value · 0.5 − remaining loan`
- A wrecked car is worth 20% of price.
- The value can go negative; the difference is paid or added to the new loan.

**Upgrades.** These map onto `CarTuning`. Stock is level 2. Levels 0–1 (detune) stay **free**. Levels 3–4 must be **bought per car** and are then adjustable freely up to the owned level.

| Setting | Level 3 "Street" (+10%) | Level 4 "Sport" (+20%) |
|---|---|---|
| EngineTorque | $500 | $1,200 |
| BrakeForce | $250 | $600 |
| Suspension | $300 | $700 |
| SteeringLock | $200 | $450 |
| RearGrip (grip tires) | $300 | $700 |

Visual upgrades: paint $150, premium paint $400, wheels $350, tint $120, courier livery $200. Visual upgrades have no effect on stats. Verify against the existing finish system (open question).

## 3. Soft debt (no game over)

- Bills are always charged. A negative `balance` **is** the debt; future income repays it automatically.
- Late fee: 5% of the shortfall, once per bill date, capped at $50.
- **While balance < 0:**
  - No upgrade, dealer or home-tier purchases.
  - Insurance cannot be raised; Full drops to Basic at the next bill.
  - Repairs and tows are still allowed down to a **credit floor of −$1,000**.
  - Below the floor, the home base offers a free **limp patch** that raises the car to 25% condition.
- Income is **never** restricted, so a debt cannot spiral.
- Missed car payments simply accrue as debt like any other bill. There is no repossession (✔ Decided 2026-11-30).
- Recovery: any week that ends with balance ≥ 0 clears the "in debt" status. The phone shows the debt and the days to the next bill.

## 4. Reputation and progression

**One reputation per player (✔ Decided 2026-11-30).** There is a single rating and a single tier, not one per app. `CareerAccount.reputation` is persistent within a save. Points per settled job and incident:

| Outcome | Points |
|---|---|
| 5★ | +3 |
| 4★ | +2 |
| 3★ | +1 |
| 2★ | 0 |
| 0★ / wreck exit | −3 |
| Citation | −5 |
| Arrest | −15 |
| Missed EMS call | −20 |

Points never drop below 0.

| Tier | Name | Points | Rating gate | Unlocks |
|---|---|---|---|---|
| 0 | Rookie | 0 | — | **Food** app |
| 1 | Courier | 40 (~1.5 shifts) | — | **Packages** app (standard and sturdy) |
| 2 | Driver | 150 (~5 shifts) | 3.5 | **Rides** app, fragile packages, dealer financing |
| 3 | Pro | 400 (~2.5 weeks) | 4.0 | Premium rides (×1.5), package stack of 3 |
| 4 | Elite | 900 (~5 weeks) | 4.5 | VIP charters (×2 base, comfort-strict), House rent tier |

- A tier is **kept once earned**; apps never re-lock.
- The rating gate applies to **premium offers only**. A Pro rated below 4.0 still sees rides but no premium ones.
- **Order rationale:**
  - Food teaches routing and the speed bonus at the lowest stakes.
  - Packages teach care through the cargo meter.
  - Passengers combine both, and add comfort, police-encounter and scared-exit consequences.
  - ✔ Decided 2026-11-30: the unlock order applies **only in Campaign**. In a Campaign save, `Offers` draws only from unlocked apps. Free play and existing saves keep every app, rides included. In Free play, tiers still gate premium rides, VIP charters, dealer financing and the House tier.
- **Offer mix:**
  - Keep three slots.
  - Each slot draws from the unlocked apps. Weights are food 1, packages 1, rides 1.2, or 1 food plus 2 of the newest app for the first shift after an unlock.
  - The existing `lerp(.12,.78,(rating−1)/4)` premium-customer chance stays as is. It is the short-term "how tips feel" signal, and reputation is the long-term unlock.
  - **Offers expire (✔ Decided 2026-11-30):** an offer not accepted within **90 real seconds (45 game minutes)** is replaced by a fresh one. This keeps the approach distance and estimate honest as the car moves. Clearing on accept, settle and pursuit stays as today.

**EMS obligation and downgrade (✔ Decided 2026-11-30).**
- **Injured pedestrian:** a pedestrian counts as injured when the vehicle contact speed is **≥ 5 m/s**. This is the same Δv at which `ReportImpact` marks a ride `rough` and considers a report. At 5 m/s, `CityWalker.ApplyImpact` deals about 7 health.
  - A pedestrian also counts as injured when accumulated health falls below 70 (the existing flee threshold), or when the pedestrian dies.
  - Contact between 3.9 m/s and 5 m/s is a knock-down: it raises the `PersonHit` street reaction but no EMS obligation.
  - From 13 m/s (the `ReportImpact` severity-3 bucket) the injury is **critical**. That changes only the news and dialogue, not the money.
  - Code gap today: a pedestrian hit is not reported to the career with a responsible driver. The phone plan lists this as a prerequisite.
- **Obligation:** the host opens it for the responsible driver. The driver must call EMS from the phone within **60 game minutes = 120 real seconds**. The window does not pause for police stops, because the phone works during them.
- **On time:** only the $150 response fee is charged.
- **Missed:** the $150 fee, the $300 missed-call fine and −20 reputation points are posted together, as one entry separate from police citations.
  - The miss also starts the **EMS downgrade** for the rest of the current shift plus the next **2 shifts**. It is stored as `downgradeUntilDay = day + 3`.
  - During the downgrade, the premium-customer chance is **0**. Premium rides and VIP charters are hidden, and every offer is a budget (9% tip) customer.
  - Tiers and unlocked apps never drop.
  - A second miss during a downgrade restarts the period from that day; it does not stack.

**New Campaign (✔ Decided 2026-11-30):** a new Campaign starts a fresh account: rating 4.0 with an empty review window, 0 reputation, Rookie tier and $150. Nothing carries over from Free play or an earlier Campaign. A Free-play save keeps its own rating and reputation. An existing pre-Phase-1 save becomes Free play with its balance and rating and 0 reputation points (✔ Applied 2026-11-30).

## 5. Home base

- It is picked from `CareerStreets.homes` by the Phase 1 lookup, falling back to the nearest residential building.
- **Start of day:** `Morning()` places the car at home, then shows the bills due, the debt and the queued apps.
- **End of day:** "End day" can be chosen early **only at home**; otherwise the shift closes at 5 AM wherever the car is.
  - Either way, the car is saved in `parkedDistrict/parkedAt`.
  - Ending at home also gives a free overnight **limp patch to 25%** if the car is below that.
- **Saving:** the existing `Save()` writes on every job. The home-base close is the guaranteed checkpoint and receipt.
- **Rent link:** the rent tier is the home tier.

| Home | Rent per week | Overnight service | Cars stored |
|---|---|---|---|
| Room | $200 | None (street parking) | 1 |
| Apartment | $300 | Limp patch | 1 |
| House | $500 | Overnight repair of 10 condition points | 2 |

## 6. Multiplayer

- **Accounts:** one `CareerAccount` per player key. Wallets, reputation, bills, cars and homes are all per player.
- **Authority:** the host remains authoritative, as today, for bills, repairs, purchases, cargo damage, fines and payouts. A guest's purchase is a request that the host validates against the guest's balance.
- **Shared car:**
  - The job owner keeps 100% of the entry, as today.
  - The helper (`SharedBag`/`helper`) receives a separate **assist entry of 20% of base**, funded by the game and not deducted.
  - Cargo damage follows the car's driver at impact.
  - Citations go to the driver, per the career plan.
  - **Repairs are charged to the car's owner** (✔ Decided).
- Bills are charged at the host's `Morning()` for all accounts in the session. An absent guest's bills wait until their next session (no offline debt).

## 7. Tuning table

New constants live in a new `Assets/Drive/CareerEconomy.cs` (static, cents) unless another location is noted.

| Constant | Value | Location |
|---|---|---|
| FoodBase / FoodPerMetre | 310 / 1.12 | `DriverCareer.Offers` → move to CareerEconomy |
| RideBase / RidePerMetre | 390 / 1.12 | same |
| PackageBase / PackagePerMetre | 450 / 1.25 | CareerEconomy |
| FragileMult / SturdyMult / PremiumRideMult / VipMult | 1.4 / 0.9 / 1.5 / 2.0 | CareerEconomy |
| SpeedBonusMax | 0.60 | `CareerJob.Bonus` |
| EstimatePad / EstimateSpeed | 65 s / 6 m/s | `DriverCareer.Offers` |
| TipPremium / TipBudget | 0.30 / 0.09 | `DriverCareer.Settle` |
| PremiumChanceLow / High | 0.12 / 0.78 | `DriverCareer.Offers` |
| ReviewWindow / StartRating | 6 / 4.0 | `CareerAccount` |
| StackExtraPay | +10% base | CareerEconomy |
| CargoForgiveDv | 3.5 m/s | CareerEconomy (matches `ReportImpact` threshold) |
| CargoK fragile / standard / sturdy | 1.2 / 0.6 / 0.3 | CareerEconomy |
| CargoFullPay / CargoZeroPay / CargoNoTip | 90 / 20 / 70 % | CareerEconomy |
| StartBalance | 15000 | `CareerAccount` init |
| WeekDays | 7 | CareerEconomy / `CareerShift.Morning` |
| Rent Room / Apt / House | 20000 / 30000 / 50000 | CareerEconomy |
| Insurance None / Basic / Full | 0 / 9000 / 16000 | CareerEconomy |
| Basic deductible / share; Full deductible / share | 5000 / 50%; 2500 / 85% | CareerEconomy |
| ClaimSurcharge / Cap / ClaimMin | +10% / +50% / 20000 | CareerEconomy |
| StarterLoan / Weeks | 15000 / 12 | CareerEconomy |
| RepairPerPoint / FlatTire / Wreck | 250 / 3500 / 60000 | CareerEconomy |
| RoadsideMult | 1.5 | CareerEconomy |
| TowNear / TowFar / TowNearRadius | 4000 / 7500 / 500 m | CareerEconomy |
| FineMinor / FinePursuit | 2500 / 6500 | `DriverCareer.Police.Resolve` |
| Impound / InjuryCitation / EmsFee / MissedEmsFine / NoYield / Hospital | 25000 / 20000 / 15000 / 30000 / 9000 / 12000 | CareerEconomy |
| EmsInjuryDv / EmsCriticalDv / EmsInjuryHealth | 5 m/s / 13 m/s / 70 | CareerEconomy (ties to `ReportImpact` and `CityWalker.ApplyImpact`) |
| EmsCallWindow | 60 game min = 120 real s | CareerEconomy |
| EmsDowngradeShifts / EmsDowngradePremiumChance | 2 (after the current shift) / 0 | CareerEconomy; `DriverCareer.Offers` |
| OfferLifetime | 90 real s (45 game min) | CareerEconomy; `DriverCareer.Offers` |
| DealerDown / LoanMarkup / LoanWeeks | 20% / 1.10 / 20 | CareerEconomy |
| TradeDepreciation / WreckSalvage / UpgradeResale | 0.75 / 0.20 / 0.50 | CareerEconomy |
| Upgrade prices | see §2 table | CareerEconomy, gated in `CarTuning.Adjust` |
| LateFee / Cap / CreditFloor / LimpPatch | 5% / 5000 / −100000 / 25 | CareerEconomy |
| Rep points ★5..★2 / 0★ / cite / arrest / missed EMS | 3,2,1,0 / −3 / −5 / −15 / −20 | CareerEconomy |
| Tier thresholds / rating gates | 0,40,150,400,900 / –,–,3.5,4.0,4.5 | CareerEconomy |
| AssistShare | 20% base | CareerEconomy |

## 8. Acceptance scenarios

| # | Scenario | Pass |
|---|---|---|
| A1 | An instrumented Frederick shift logs per-job metres, cycle time, bonus and tip, played by three driving bots or testers | Average-profile net within ±20% of $188 (today) and $195 (Phase 3); otherwise retune before Phase 3 |
| A2 | 7 average shifts with Apartment, Basic and the starter loan | Bills of $540 paid with **≥ $650** left over, after ~$60 of repairs |
| A3 | 7 reckless shifts | Ends **below** the careful run; at least one shift has repairs plus cargo losses over $100 |
| A4 | 7 careful shifts | Covers bills with **≥ $450** left over |
| A5 | Fragile package, one 4 m/s scrape, then one 6 m/s hit | Scrape costs < 5%; hit costs ~29%; pay is scaled; ≤ 4★; tip zeroed only below 70% |
| A6 | Rear-ended at a standstill with a fragile package | No rating loss; cargo takes half damage |
| A7 | Balance $100 at bill day | Balance −$440, late fee $22, shop locked, repairs allowed, positive week clears status |
| A8 | Balance at the −$1,000 floor with a disabled car | Tow is posted; limp patch to 25% at home; can keep working |
| A9 | Campaign: reach 40 / 150 points | Packages, then Rides, appear in the next offers; first-shift weighting applied; tiers never re-lock after a bad day |
| A10 | Buy EngineTorque Street | Slider can reach level 3 but not 4; trade-in adds 50% of $500 |
| A11 | Two players in a shared car, guest helping deliver host food | Host entry 100%, guest assist entry 20% of base; the host's car repair goes to the host |
| A12 | Guest causes a pursuit while the host works across town | Only the guest pays the fine and loses reputation; host bills are unaffected |
| A13 | Hit a pedestrian at 6 m/s, then wait out 120 real s without calling | Fee $150 + fine $300 posted, −20 reputation, no premium offers for the rest of the day plus 2 shifts (the third morning is back to normal), tier and apps unchanged. A 4 m/s knock-down opens no obligation. Calling within the window charges only $150. |
| A14 | Free play and an existing pre-Phase-1 save, both at 0 reputation | Food, packages and rides all offered; R costs 1.5× shop price; tuning is capped at owned upgrades; Sandbox R stays free |
| A15 | Leave an offer unaccepted for 90 real s | It is replaced with a fresh offer from the current position |
| A16 | Miss two car payments | Both accrue as debt with late fees; the car stays with the player |
| A17 | Start a new Campaign after a Free-play save at 4.8 and Pro | Campaign opens at 4.0, Rookie, $150, Food only |

## Open questions
1. Which `CityFleet` models map to each dealer class, and which is the starter car?
2. Does the "Vehicle finish" work already provide paint and wheels to price, or is it new art?
3. `ShopSign.kind` values beyond `restaurant` are unknown. Phase 1 needs the package origins and the dealer and repair-shop lookups.
4. A shift is 40 real minutes and runs 9 AM–5 AM at 2 real minutes per game hour. Is that the intended pacing for weekly bills?
