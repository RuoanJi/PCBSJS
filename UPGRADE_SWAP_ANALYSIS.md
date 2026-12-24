# PC Building Simulator — Job Part-Swapping ("Grey-Area") Analysis & Email Page Integration Proposal

This document analyzes how **PC Building Simulator** (`Assembly-CSharp-firstpass.dll`) determines which customer parts can be removed and kept during upgrade, repair, and other jobs, and proposes how to integrate an automated **Swap Analyzer** into the Email app (`EmailAppPatches.cs`).

---

## 1. How the Game's Part-Lock & Reimbursement Mechanics Work

### 1.1 Part Locking (`Job.SetUpComputerForJob`)
When a job is generated (`Job.Init` → `GenerateComputer` → `SetUpComputerForJob`), the game builds `m_startComputer` **immediately** (even while the email is still unread/unaccepted) and runs:

1. **Lock everything to the job:**
   ```csharp
   foreach (PartInstance part in save.GetAllParts())
       part.LockToJob(m_id); // sets part.m_jobId = m_id
   ```
2. **Apply every objective (including hidden objectives):**
   ```csharp
   foreach (Objective objective in m_objectives) {
       objective.ConditionComputer(save);       // ReplacePartObjective calls SetBroken() -> m_jobId = 0
       objective.UnlockReplaceableParts(save);  // calls part.UnlockJob() -> m_jobId = 0
   }
   ```

### 1.2 What Happens When You Remove an Unlocked Part (`ComputerSave.CheckStatus`)
When checking whether a customer PC is ready to return, `ComputerSave.CheckStatus` only flags **"Missing customer's part"** (`REPLACE_CUSTOMER`) if **any** part sitting in your inventory still has `x.GetJobId() == m_status.jobID`.

- If a part's `m_jobId == 0` (unlocked), removing it places it into your inventory as **your own used part** (`CanSell() == true` as long as `m_canSell == true`).
- You can **sell it** for `part.GetResaleValue()` (`PartDesc.m_sellPrice`, discounted if broken), or **reuse it** in PCBay builds or future customer jobs.
- **No quality/downgrade check exists on collateral unlocked parts.** Only `ReplacePartObjective` overrides `InstalledInferiorPart()`; for all other unlocked parts (e.g., Motherboard, Cooler, PSU on a CPU upgrade), the game only requires that the PC still boots, has all mandatory slots filled, passes all cables/loops checks, and satisfies the job's objectives.

### 1.3 Budget & Reimbursement Math (Why This Is Profitable)
- **What the customer pays you (`Job.GetCash`):**
  ```
  Total Payout = m_cashReward (Labour) + Sum(GetNewParts().GetBudgetValue())
  ```
  where `GetNewParts()` is every `PartInstance` in the final PC that was not in `m_startComputer`.
  - A **new** part's `GetBudgetValue()` is its full shop price (`m_price`).
  - A **used** part's `GetBudgetValue()` is `GetResaleValue() * CareerConstants.s_invoiceUsedValue / 100`.
- **Budget check (`MeetBudgetObjective`):**
  ```
  Sum(GetNewParts().GetBudgetValue()) <= job.m_budget * (100 + CareerConstants.s_budgetGracePercentage) / 100
  ```
- **Net result:** As long as the total `GetBudgetValue()` of **all** parts you install (the required upgrade + any cheap replacement Mobo/Cooler/PSU/etc.) fits inside the job's budget (+ grace %), **the customer reimburses you for every replacement part you installed**, and you **pocket the customer's original unlocked parts for free**.

---

## 2. Complete Matrix of Swappable Parts by Objective Type

### 2.1 Built-In Cascade Rules (`Objective.UnlockReplaceableParts`)
Whenever an objective unlocks a set of `PartDesc.Type`s via the base helper `Objective.UnlockReplaceableParts(save, params PartDesc.Type[] types)`, the game automatically applies three cascades:

| If `types` includes… | The game ALSO unlocks… |
|---|---|
| **`CPU`** | `MOTHERBOARD`, `AIR_COOLER`, `LIQUID_COOLER`, `CPU_BLOCK`, **`PSU`** |
| **`GPU`** | `WATER_COOLED_GPU`, **`PSU`** |

> **Key takeaway:** Any objective that unlocks `CPU` also unlocks the **PSU** (not just Motherboard and Cooler). Any objective that unlocks `GPU` also unlocks the **PSU** (and any water-cooled GPUs).

### 2.2 Base-Game Objectives (All Overrides of `UnlockReplaceableParts`)

Because a job can have multiple objectives (including hidden ones), the actual unlocked set for a job is the **union** of all objectives on that job.

| Objective Class / In-Game Prompt | Direct `types` Unlocked | **All Swappable Parts (Including Cascades)** | Objective Completion Rule & Notes |
|---|---|---|---|
| **`UpgradePartObjective` — CPU**<br>*"Upgrade CPU"* | `CPU` | **CPU, Motherboard, Air Cooler, Liquid Cooler, CPU Block, PSU** | Must install an active CPU with `GetQuality() > originalQuality` (or equal to best shop CPU). Mobo, Cooler, and PSU can be swapped for any compatible cheaper part! |
| **`UpgradePartObjective` — GPU**<br>*"Upgrade Graphics Card"* | `GPU` | **GPU, Water-Cooled GPU, PSU** | Must install an active GPU/WC-GPU with `GetQuality() > originalQuality`. **PSU** can be downgraded/swapped as long as wattage covers peak draw. |
| **`UpgradePartObjective` — RAM**<br>*"Upgrade RAM"* | `RAM` | **RAM** (all sticks) | Must satisfy `GetRAM() > m_refGB` **AND** `GetMinRAMRating() > m_minRamRating` (both capacity and speed must improve). |
| **`UpgradePartObjective` — Storage**<br>*"Upgrade HDD / SSD / M.2"* | Resolved `m_partType` (`HDD`, fallback `SSD`, fallback `M2`) | **Only that single storage type** (`HDD` *or* `SSD` *or* `M2`) | Must satisfy `GetStorage() > m_refGB`. Note: if PC has both HDD and SSD and objective is `HDD`, only HDDs are unlocked. |
| **`UpgradePartObjective` — Other**<br>*(Mobo, PSU, Cooler, Fan, etc.)* | `m_partType` | **Only `m_partType`** | Must install active part of `m_partType` with `GetQuality() > originalQuality`. |
| **`RamObjective`**<br>*"Upgrade to X GB of RAM"* | `RAM` | **RAM** (all sticks) | Only checks `GetRAM() >= m_target` (does **not** check RAM speed!). High-speed customer sticks can be swapped for cheaper slower sticks totaling `>= X GB`. |
| **`StorageObjective`**<br>*"Upgrade to X GB of Storage"* | `HDD`, `SSD`, `M2` | **HDD, SSD, M.2** (all drives) | Only checks `GetStorage() >= m_target`. Expensive SSD/M.2 drives can be kept and replaced with cheap large HDDs (just remember OS transfer if replacing boot drive). |
| **`DoubleGPUObjective`**<br>*"Install dual GPUs"* | `GPU` | **GPU, Water-Cooled GPU, PSU** | Needs `> 1` active GPU/WC-GPU. Even though the customer expects a 2nd matching GPU, their **original GPU and PSU are both unlocked** (you can swap in 2 cheap GPUs + cheap PSU if budget allows!). |
| **`BenchmarkScoreObjective`**<br>*"Upgrade PC to score X in 3DMark"* | `CPU`, `GPU`, `RAM` | **CPU, GPU, Water-Cooled GPU, RAM, Motherboard, Air Cooler, Liquid Cooler, CPU Block, PSU** | Almost the entire rig is unlocked! Any combo hitting the target 3DMark score within budget works. |
| **`CanPlayObjective`**<br>*"Upgrade to run/play `<Game>`"* | `CPU`, `GPU`, `RAM`, `HDD`, `SSD`, `M2` | **CPU, GPU, Water-Cooled GPU, RAM, HDD, SSD, M.2, Motherboard, Air Cooler, Liquid Cooler, CPU Block, PSU** | Everything except Case, Case Fans, Radiators, Reservoir. |
| **`InstallPartObjective`**<br>*"Install `<Specific Part>`"* | `targetPart.m_type` | **`targetPart.m_type` + CPU/GPU cascades** | If the requested part is a CPU, **Mobo + Coolers + CPU Block + PSU** are unlocked; if a GPU, **WC-GPU + PSU** are unlocked. |
| **`ReplacePartObjective`**<br>*"Replace broken `<Part>`"* | `m_partType` | **`m_partType` + CPU/GPU cascades** | Even on a **Fix / Diagnose** job: a broken CPU unlocks **Mobo + Coolers + PSU**; a broken GPU unlocks **PSU** (and any second working GPU)! |
| **`AIOWaterCooledObjective`**<br>*"Install AIO Water Cooler"* | `AIR_COOLER`, `CASE_FAN` | **Air Cooler, Case Fans** *(DLC: + CPU Block, Radiator, Reservoir, WC-GPU)* | Note: `LIQUID_COOLER` is not unlocked in base game. |
| **`CustomWaterCooledCPUObjective`**<br>*(CWC CPU / GPU / Both)* | `CASE_FAN` + (`AIR_COOLER`, `LIQUID_COOLER` if CPU) + (`GPU` if GPU) | **CWC CPU:** Case Fans, Air/Liquid Cooler<br>**CWC GPU:** Case Fans, GPU, WC-GPU, **PSU**<br>**CWC Both:** Case Fans, Air/Liquid Cooler, GPU, WC-GPU, **PSU** | Any CWC objective involving GPU triggers the `GPU` → `PSU` cascade. |
| **`RunBenchmarkObjective`**<br>*"Run 3DMark"* *(also a common hidden objective!)* | `PSU`, `AIR_COOLER`, `LIQUID_COOLER`, `CASE_FAN` | **PSU, Air Cooler, Liquid Cooler, Case Fans** | Frequently generated as a **hidden objective** on upgrade jobs, quietly unlocking the PSU, Cooler, and Case Fans even on RAM/Storage jobs! |
| **`InstallLightsObjective`**<br>*"Install X RGB/Lighting parts"* | *All parts* | **EVERY PART IN THE PC** (`save.GetAllParts()`) | Loops over every `PartInstance` and calls `UnlockJob()`. Literally every removable component is unlocked! |
| **`OverclockObjective`** | *(Base: none)* | **Base game: None**<br>**DLCs:** Air Cooler, Case Fans, Liquid Cooler, PSU, Radiator | — |

### 2.3 DLC Objectives (Esports & IT Support)
- **Unlocks ALL parts:** `EsportsAtLeastXBrandPartsObjective`, `EsportsLightEffectObjective`, `EsportsNoLightsObjective`
- **Unlocks almost all parts:** `EsportsInstalledAndPlayableObjective` (`CPU, GPU, RAM, HDD, SSD, M2, LIGHTING, CASE_FAN` + CPU/GPU cascades)
- **Unlocks `m_partType` (+ CPU/GPU cascades):** `EsportsPartMustBeBrandObjective`, `EsportsReplaceMissingPartObjective`, `ITSupportInstallHddSpeedValueObjective`, `ITSupportInstallRGBPartObjective`
- **Unlocks `PSU`:** `ITSupportInstallPSUWattsValueObjective`

---

## 3. Practical Constraints & Gotchas

1. **Hidden Objectives:**
   - `AllNewPartsObjective` ("use only new parts") is a common hidden objective; installing used parts into unlocked slots will forfeit a bonus star (though it won't outright fail the job unless visible).
   - `RunBenchmarkObjective` (hidden) can *help* you by unexpectedly unlocking PSU/Cooler/Case Fans.
   - `UseBrandObjective` / `NoThermalThrottleObjective` / `StableObjective` may also be present; downgrading cooling too aggressively on a high-TDP CPU can cause thermal throttling.
2. **Physical & Electrical Compatibility:**
   - Swapping a **Motherboard** requires matching the case form factor, supporting the new CPU socket, having enough RAM slots/speed for locked RAM, and having M.2/PCIe slots for any locked M.2/GPU parts.
   - Swapping a **PSU** requires enough wattage for peak power draw (`ComputerSave.GetPeakConsumption()`), otherwise the PC will BSOD under load.
   - Swapping a **Boot Storage Drive** requires installing OS from USB drive (`INSTALL_OS`).
3. **Budget Headroom:**
   - The total `GetBudgetValue()` of all installed parts (mandatory upgrade + collateral replacements) must stay `<= budget * (100 + s_budgetGracePercentage) / 100`.
   - Even if you only have \$40 of leftover budget after the required upgrade, swapping a \$200 customer PSU for a \$35 PSU nets you a **\$100+ resale value PSU for \$0 net cost** (the customer pays you the \$35 back!).

---

## 4. Proposal: Integrating a "Swap Analyzer" into the Email Page

### 4.1 Why This Can Be 100% Exact (Zero Guesswork)
Because `Job.SetUpComputerForJob()` already executes when the email arrives, **`job.GetStartComputer()` already has the exact ground-truth `PartInstance.GetJobId()` on every single part** — even **before** you click Accept!

```csharp
ComputerSave startPc = job.GetStartComputer();
// Unlocked & keepable parts (excluding case/non-sellable):
var unlockedParts = startPc.GetAllParts()
    .Where(p => p != null && p.GetJobId() == 0 && p.GetPart().m_type != PartDesc.Type.CASE && p.GetPart().m_canSell);
```

This automatically captures:
- All visible objective unlocks and cascades (`CPU` → Mobo/Cooler/PSU, `GPU` → PSU, etc.)
- Any **hidden objective** unlocks (like hidden `RunBenchmarkObjective` unlocking PSU/Cooler/Fans)
- Broken parts from `ReplacePartObjective` (which we can distinguish via `p.IsBroken()`)

### 4.2 Proposed UI Placement in `EmailAppPatches.cs`

`EmailAppPatches.RebuildShoppingListPanel(EmailPane pane)` already injects a clean, native Unity UI vertical stack (`ShoppingListPanel`) right below `EmailJobDetails` inside `EmailPane.m_pane.content`, where `WillItRunSpecSection` is also rendered.

We can add a collapsible **"Swap Opportunities"** section directly inside that same stack (below Shopping List / Will It Run Spec) for any non-`BUILD`, non-`MESSAGE` job that has at least one working unlocked part (`p.GetJobId() == 0 && !p.IsBroken()`):

#### A. Compact Summary Header (always visible when unlocked parts exist)
- **Header bar** (distinct accent color, e.g., warm amber/gold or dark slate-green):
  - Title: `Swap Opportunities (4 parts • Keep value: $485)`
  - Right-side toggle button: `▾ Details` / `▸ Hide` (persisted per-session or collapsed by default to keep the Email pane uncluttered)
  - Optional warning badge if `job.HasObjective(Objective.Type.ALL_NEW_PARTS)` (visible only, or configurable whether to peek at hidden objectives — **worth deciding if you want "spoiler-free" or "full-info" mode!**).

#### B. Expanded Part Breakdown Table (one row per unlocked working part)
For each unlocked working part on `job.GetStartComputer()`:
| Column | Content |
|---|---|
| **Slot / Role** | e.g., `CPU (Target)`, `Mobo (Collateral)`, `Cooler (Collateral)`, `PSU (Collateral)` — tagging whether the part is a direct objective target vs. a **collateral** grey-area swap |
| **Customer's Part** | `pd.m_uiName` (e.g., `ASUS ROG MAXIMUS X HERO`) |
| **Keep Value** | `$part.GetResaleValue()` (exact sell value if you pocket it) |
| **Min Swap Cost** | Cheapest compatible shop part (or cheapest in-inventory used part if allowed) that fits the rig, e.g., `~$55` (new) |
| **Action** | Quick button `Shop` → opens Shop pre-filtered to that part type (or sorted by price ascending) via `OsNavigation`, or `+ Plan` to add the cheapest compatible swap directly to the job's Shopping List! |

#### C. Budget Headroom & Net Profit Summary Row (Footer)
- Shows:
  - **Remaining Budget:** `budget - plannedCost` (live-updated as you add parts to the Shopping List!)
  - **Max Budget w/ Grace:** `budget * (100 + CareerConstants.s_budgetGracePercentage) / 100`
  - **Collateral Profit Estimate:** If you swap the collateral parts whose `cheapestCompatibleCost` fits inside remaining budget, display:
    - `Est. Extra Profit: +$310 (fits in $140 remaining budget)`
- Also optionally add a tiny **pill/icon on `EmailRowBase`** (in the inbox list) showing e.g. `+$310` or a small gold dot on jobs with high-value collateral swaps so you can spot lucrative jobs before even clicking them!

### 4.3 Suggested Implementation Architecture (Clean, Modular)

1. **`JobSwapAnalyzer.cs`** (new pure-logic helper class):
   - `Analyze(Job job)` → returns `JobSwapReport`:
     - `List<SwappablePartInfo> Parts` (each with `PartInstance`, `PartDesc`, `bool IsCollateral`, `int ResaleValue`, `PartDesc CheapestShopReplacement`, `int CheapestShopPrice`, `PartInstance CheapestInventoryReplacement`)
     - `int Budget`, `int BudgetWithGrace`, `int CurrentPlannedCost`
     - `int TotalCollateralResaleValue`, `int EstimatedBestExtraProfit`
     - `bool HasAllNewPartsVisible`, `bool HasAllNewPartsHidden`
   - **Cheapest compatible replacement finder:**
     - Queries `PartsDatabase.GetAllParts()` filtered by `CareerStatus.Get().IsAvailableInShop(p)` (for new parts) and basic compatibility with `startPc`:
       - **PSU:** `m_wattage >= startPc.GetPeakConsumption()` (plus a small safety margin) and fits case PSU size.
       - **Cooler:** matches CPU socket and fits case cooler height.
       - **Motherboard:** matches new/current CPU socket, case form factor, and has enough RAM/M.2/PCIe slots for locked parts.
       - **RAM / Storage / GPU / Case Fans:** matches type/form factor.
     - For **target** parts (e.g., `UpgradePartObjective` CPU/GPU), finds the cheapest shop part with `GetQuality() > original.GetQuality()` so you immediately know the **minimum mandatory upgrade cost** and therefore the **exact remaining budget** for collateral swaps!
2. **`EmailAppPatches.cs`** (UI integration):
   - Call `BuildSwapAnalyzerSection(panel.transform, pane, job, font)` inside `RebuildShoppingListPanel` right after `BuildWillItRunSpecSection`.
   - Reuses existing `UiHelper` components, `ShoppingListStore.OnChanged` auto-refresh (so remaining budget updates live as you add/remove shopping list items!), and `OsNavigation` to jump straight to the Shop.
   - Clean teardown in `Cleanup()` (already handled since it lives inside `ShoppingListPanel` which is destroyed/rebuilt cleanly on hot-reload).

---

## 5. Open Design Decisions Before Implementing

1. **Spoiler policy for hidden objectives:**
   - `m_startComputer` already has hidden-objective unlocks baked into `m_jobId == 0`. Should the analyzer show **all** actually unlocked parts (including hidden `RunBenchmarkObjective` unlocks) and warn about hidden `AllNewPartsObjective`, or strictly hide hidden-objective info?
2. **Replacement source:**
   - Should "Min Swap Cost" recommend **cheapest new shop parts only** (100% safe for 5-star ratings even with hidden `AllNewParts`), or also show a toggle/column for **used parts in your inventory**?
3. **One-click "+ Plan" vs. "Shop" button:**
   - Would you like a one-click button to jump to the Shop filtered to that part's category/cheapest item, or also a `+ Plan` button that adds the cheapest compatible swap directly to the job's Shopping List?
