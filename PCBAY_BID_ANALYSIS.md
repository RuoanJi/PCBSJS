# PC Building Simulator — PCBay Whole-PC Bid Price Analysis & Profit Strategy

This document analyzes how **PC Building Simulator** (`Assembly-CSharp-firstpass.dll`) calculates whole-PC auction bid prices and buy offers on **PCBay**, evaluates profit maximization strategies, and records the exact formulas and runtime hooks needed to build a PCBay profit calculator later.

---

## 1. Exact Game Mechanics (Decompiled)

### 1.1 Per-Part Resale Value (`PartInstance.GetResaleValue`)
Every individual part's base resale value is its `PartDesc.m_sellPrice` (loaded from the game's parts table, typically ~1/3 of shop `m_price`), discounted if broken:

```csharp
public int GetResaleValue()
{
    int num = GetPart().m_sellPrice;
    if (IsBroken())
    {
        num = (int)((float)num * (1f - (float)CareerConstants.s_brokenDiscount / 100f));
    }
    return num;
}
```

### 1.2 Whole-PC Resale Value (`ComputerSave.GetResaleValue`)
A complete PC's valuation sums `GetResaleValue()` across **every installed non-proxy part**, multiplies that **entire sum** by a 3DMark bonus factor, and then adds a flat OS boot bonus:

```csharp
public int GetResaleValue()
{
    int num = GetAllParts().Sum((PartInstance x) => x.GetResaleValue());
    int num2 = (m_status.benchMarkIsCurrent ? (m_status.lastBenchMark - CareerConstants.s_benchmarkForNoBonus) : 0);
    if (num2 > 0)
    {
        float num3 = Mathf.Min(1f, (float)num2 / (float)(CareerConstants.s_benchmarkForMaxBonus - CareerConstants.s_benchmarkForNoBonus));
        num += (int)((float)num * num3 * (float)CareerConstants.s_maxBenchmarkBonusPercentage / 100f);
    }
    if (m_status.bootedToOS)
    {
        num += CareerConstants.s_canBootResaleBonus;
    }
    return num;
}
```

#### Parts Included in `GetAllParts()`
`GetAllParts()` returns all non-null, non-proxy `PartInstance`s from:
- **Single slots (`GetSingleParts`):** `caseID`, `motherboardID`, `cpuID`, `cpuCoolerID`, `psuID`
- **Array slots:** `ramSlots`, `pciSlots`, `storageSlots`, `m2Slots`, `radiatorSlots`, `reservoirSlots`, `caseFanSlots`

*(Cables, pipes, coolant, and case sub-part proxies are excluded.)*

#### Key Properties of the Valuation Formula
1. **3DMark scales the ENTIRE PC's `BaseSum`**, not just CPU/GPU/RAM. Every installed drive, M.2, fan, cooler, PSU, motherboard, radiator, reservoir, and case gets multiplied.
2. **Hard cap at `s_benchmarkForMaxBonus`:** Because of `Mathf.Min(1f, ...)`, any 3DMark score above `s_benchmarkForMaxBonus` (default `10,000`) adds **0%** additional multiplier.
3. **Flat boot bonus is added AFTER the multiplier:** `s_canBootResaleBonus` (default `+$100`) is not multiplied by the 3DMark bonus.
4. **`OnChangePart()` invalidation trap (`ComputerCareerStatus`):**
   ```csharp
   public void OnChangePart()
   {
       bootedToOS = false;
       ranBenchMark = false;
       ranOCCT = false;
       benchMarkIsCurrent = false;
   }
   ```
   Adding, removing, or swapping **any** part resets both `bootedToOS` and `benchMarkIsCurrent` to `false`, wiping out both the 3DMark multiplier and the boot bonus until you boot to OS and run 3DMark again.

---

### 1.3 3DMark Score Formula (`ComputerSave.Get3dMarkScore`)
```csharp
public int Get3dMarkScore()
{
    return (int)(1f / (0.85f / (float)Get3dMarkGPUScore() + 0.15f / (float)Get3dMarkCPUScore()));
}
```
- **GPU Score (85% harmonic weight):**
  - `Get3dMarkGPUTestScore(test)` uses `Math.Min(activeGpuCount, 2)` and `PartDescGPU.Test(gpuClock, gpuMemClock, test, numGpus)`.
  - `Get3dMarkGPUScore() = Max(s_min3DMarkGPU, (int)(328f / (1f/test1 + 1f/test2)))`.
- **CPU Score (15% harmonic weight):**
  - `PartDescCPU.Test(cpuClock, memChannels, ramSpeed)` = `Max(s_min3DMarkFPS, coefCoreClock * cpuClock + coefMemChannel * memChannels + coefMemClock * ramSpeed + adjustment)`.
  - Divided by `8f` if thermally throttled (`GetCPULoadInternalTemp() >= GetCPUShutdownTemp()`).
  - `Get3dMarkCPUScore() = Max(s_min3DMarkCPU, (int)(298f * cpuTestScore))`.
- **Overclocking** has no separate valuation multiplier; it increases profit strictly by raising `lastBenchMark` toward `s_benchmarkForMaxBonus` (10,000) for free.

---

### 1.4 Auction Bidding & The Case Market Multiplier (`Auction`)
When a PC is listed on PCBay (`CareerStatus.StartAuction(ComputerSave)`):

```csharp
public Auction(ComputerSave item, int daysToGo)
{
    Tutorial.OnAuctionStart();
    m_computerItem = item;
    m_bid = 0;
    m_daysToGo = daysToGo;
    m_item = item.caseID;             // <-- ONLY the Case is stored as m_item!
    m_value = item.GetResaleValue();
}
```

At the end of each day (`Auction.OnDayEnd`):
```csharp
public void OnDayEnd()
{
    if (m_daysToGo <= 0) return;
    m_daysToGo--;
    int baseBid = GetBaseBid(m_daysToGo + 1);
    int baseBid2 = GetBaseBid(m_daysToGo);
    int num = Random.Range(1, CareerConstants.s_maxBidsPerDay + 1);
    for (int i = 0; i < num; i++)
    {
        int num2 = Random.Range(baseBid, baseBid2 + 1);
        if (num2 > m_bid)
        {
            m_bid = num2;
            m_numberBids++;
        }
    }
    if (m_daysToGo == 0) Tutorial.OnAuctionEnd();
}

private int GetBaseBid(int day)
{
    return (int)Mathf.Lerp(
        (float)(m_value * CareerConstants.s_auctionStartPercentage / 100),
        (float)m_value
            * CareerStatus.Get().GetMarketValue(m_item.GetPart().m_shopCategory.ToString()) / 100f
            * CareerStatus.Get().GetMarketValue(m_item.GetPart().m_manufacturer) / 100f,
        1f - (float)day / (float)CareerConstants.s_daysForAuction
    );
}
```

#### Critical Auction Findings
1. **Only the Case controls the Market multiplier for the entire PC:**
   Because `m_item = item.caseID`, the final-day target is:
   $$\text{TargetFinalBid} = \text{ResaleValue} \times \frac{\text{Market}(\text{"CASE"})}{100} \times \frac{\text{Market}(\text{Case.m\_manufacturer})}{100}$$
   CPU, GPU, RAM, Motherboard, and PSU manufacturers' market values do **not** affect a whole-PC auction at all.
2. **Evaluated on the final day:** `GetMarketValue(cat)` defaults to `CareerStatus.Get().GetToday()`. On the last day (`m_daysToGo`: `1 -> 0`), `day = 1` and `day = 0` are both evaluated using the market values **on that closing day** (`listingDay + s_daysForAuction`).
3. **Final bid distribution:**
   Let $D = s_{\text{daysForAuction}}$, $S_{\text{start}} = m\_value \cdot \frac{s_{\text{auctionStartPercentage}}}{100}$, and $T = \text{TargetFinalBid}$ on the closing day.
   On the final day, bids are drawn uniformly from $[L, T]$ where:
   $$L = S_{\text{start}} + \frac{D - 1}{D}(T - S_{\text{start}})$$
   With $K \sim \text{Uniform}\{1, \dots, s_{\text{maxBidsPerDay}}\}$ draws, the expected maximum of $K$ uniform draws on $[L, T]$ is:
   $$\mathbb{E}[\text{FinalBid} \mid K] = L + \frac{K}{K + 1}(T - L)$$
   Averaged over $K \in \{1, \dots, N\}$ (where $N = s_{\text{maxBidsPerDay}}$):
   $$\mathbb{E}[\text{FinalBid}] = L + (T - L)\left(1 - \frac{H_{N+1} - 1}{N}\right)$$
   *(Note: if the market crashed on the final day, `m_bid` keeps the highest bid from earlier days because of `if (num2 > m_bid)`.)*
4. **Market values are deterministic per save (`ComponentMarket.GetValue`):**
   `CareerStatus.Get().GetMarketValue(cat, futureDay)` can be queried for **any future day** directly in-game, because `ComponentMarket` is a deterministic 4-octave sine wave initialized once per category!

---

### 1.5 PCBay Buy Offer Pricing (`CareerStatus.GenerateTodaysOffers`)
When PCBay generates a whole PC for you to **buy**:
- **Working PC:** Sets `bootedToOS = true`, `lastBenchMark = Get3dMarkScore()`, `benchMarkIsCurrent = true`, then sets `offer.m_cost = offer.m_computer.GetResaleValue()`. (Already includes full 3DMark + boot bonus.)
- **Broken PC (`s_percentageOfferPCsBroken`):** Picks 1 random part and calls `SetBroken()`. Crucially, it **does NOT** set `bootedToOS` or `benchMarkIsCurrent`! So `offer.m_cost` is **only `1.0x BaseSum`** (minus the broken part discount), with **0% 3DMark bonus** and **$0 boot bonus**.
- **Individual parts:** `m_cost = m_sellPrice * Market(category)/100 * Market(manufacturer)/100`.

---

## 2. Constants Reference (`CareerConstants`)

For a BepInEx plugin calculator, read these fields directly from `CareerConstants` at runtime rather than hardcoding them:

| Field | Role | Typical Default |
|---|---|---|
| `s_benchmarkForNoBonus` | 3DMark score below which bonus is 0% | `1000` |
| `s_benchmarkForMaxBonus` | 3DMark score at which bonus hits cap | `10000` |
| `s_maxBenchmarkBonusPercentage` | Max % added to `BaseSum` | `200` (+200% = 3.0x) |
| `s_canBootResaleBonus` | Flat cash bonus if `bootedToOS == true` | `100` |
| `s_brokenDiscount` | % discount on a broken part's `m_sellPrice` | *(read at runtime)* |
| `s_daysForAuction` | Auction duration in days | `5` |
| `s_auctionStartPercentage` | Starting lerp % of `m_value` | *(read at runtime)* |
| `s_maxBidsPerDay` | Max random bid rolls per day | *(read at runtime)* |
| `s_minMarketValue` | Lower bound of `ComponentMarket.GetValue` (%) | *(read at runtime)* |
| `s_maxMarketValue` | Upper bound of `ComponentMarket.GetValue` (%) | *(read at runtime)* |

---

## 3. Profit Math & Strategy Analysis

Let:
- $P$ = part shop price (`m_price`)
- $S$ = part resale value (`m_sellPrice`), with ratio $r = S / P$
- $B = 1 + \text{ratio} \times \frac{s_{\text{maxBenchmarkBonusPercentage}}}{100} \in [1.0, 3.0]$
- $M_{\text{case}} = \frac{\text{Market}(\text{"CASE"})}{100} \times \frac{\text{Market}(\text{CaseMfr})}{100}$ on closing day
- $A_{\text{roll}} \in [L/T, 1.0]$ = effective final-day auction roll factor (typically ~0.90–0.98)

Then adding **any** part to the PC adds marginal revenue:
$$\Delta \text{Revenue} \approx S \cdot B \cdot M_{\text{case}} \cdot A_{\text{roll}}$$

### 3.1 Brand-New Parts vs. Owned Used Parts

| Part Source | Marginal Cost | Marginal Profit | Optimal Rule |
|---|---|---|---|
| **Bought New** (Shop) | $P$ | $P \cdot (r \cdot B \cdot M_{\text{case}} \cdot A_{\text{roll}} - 1)$ | **Minimize cost** when $r \cdot B \cdot M_{\text{case}} \cdot A_{\text{roll}} < 1$ (normal market & $r \approx 1/3$). **Maximize spend** only when $r \cdot B \cdot M_{\text{case}} \cdot A_{\text{roll}} > 1$ (high `CASE` × `CaseMfr` market or high-$r$ parts). |
| **Owned Used** (Inventory / Swapped) | $S \cdot M_{\text{part}} \cdot A_{\text{roll}}$ *(loose PCBay opportunity cost)* | $S \cdot A_{\text{roll}} \cdot (B \cdot M_{\text{case}} - M_{\text{part}})$ | **Always positive** whenever $B \cdot M_{\text{case}} > M_{\text{part}}$ (e.g. $3.0 \times 1.0 - 1.0 = +2.0S$). **Never sell used parts loose**—stuff your most expensive spare parts into every empty slot of a 10,000+ PC. |
| **Broken PCBay PC** | $1.0 \times \text{BaseSum}_{\text{broken}}$ + replacement part | $\approx (B \cdot M_{\text{case}} \cdot A_{\text{roll}} - 1) \cdot \text{BaseSum} + \$100 - \text{RepairCost}$ | **Highest ROI in the game.** Buy at < 1x, replace 1 broken part, boot + 3DMark to ~10k, sell at ~3x. |

### 3.2 Concrete Rules for Maximum Profit
1. **Hit ~10,000 3DMark, not higher:** Overbuilding CPU/GPU/RAM past `s_benchmarkForMaxBonus` gives zero extra multiplier. Use **overclocking** (free) and prioritize GPU (85% weight) to cross 10,000 cheaply.
2. **Stuff every empty slot with owned used parts:** Extra SATA drives, M.2s, RAM sticks, case fans, coolers, radiators, reservoirs, and higher-value spare cases/PSUs/mobos all get tripled inside a 10,000-score PC.
3. **Time the Case + Case Manufacturer market:** Pick a case whose manufacturer (combined with `CASE`) peaks on `today + s_daysForAuction`.
4. **Assemble everything before benchmarking:** Never modify any part after running 3DMark, or `OnChangePart()` will silently zero out both `bootedToOS` and `benchMarkIsCurrent`.

---

## 4. Calculator Design Notes (Future Implementation)

When building the PCBay Profit Calculator (either in `pcbsjs.html` or as an in-game BepInEx UI/patch):

1. **Data Needed per Part:**
   - Currently `pcbsjs_db.json` exports `price` (`m_price`) but **not** `sellPrice` (`m_sellPrice`). Add `sellPrice` to the DB exporter (or read `PartDesc.m_sellPrice` directly in-game) so exact $r = S / P$ is known per part.
2. **In-Game Live Market Forecast:**
   - Because `CareerStatus.Get().GetMarketValue(key, day)` is deterministic, a mod can forecast the exact closing-day multiplier `GetMarketValue("CASE", today + D) * GetMarketValue(caseMfr, today + D) / 10000f` for every case manufacturer and recommend the **best case + listing day**.
3. **Broken PCBay Offer Evaluator:**
   - For each daily `Offer` where `offer.m_computer != null`, compute:
     - `CurrentCost = offer.m_cost`
     - `BrokenPart` + cheapest repair cost (from inventory or shop)
     - `Projected3DMark` (stock & overclocked)
     - `ProjectedFinalBid` (min / expected / max) and `NetProfit` / `ROI%`.
4. **Slot-Stuffing Optimizer:**
   - Given a target 10,000+ 3DMark build and the player's used inventory, greedily fill open `storageSlots`, `m2Slots`, `ramSlots` (matching DDR/speed without hurting 3DMark), `caseFanSlots`, `radiatorSlots`, and `reservoirSlots` with the highest-`m_sellPrice` unused parts, displaying the extra profit gained vs. selling those parts loose.
