# Sleep × TravelPet 自然交互设计：旅途作息

> 设计日期：2026-12-21
> 基础：Sleep 已通过 `ITravelPetApi` 实现自动睡眠时 `PauseTrip`、醒后恢复自己暂停的同一趟旅行；`Mode=true` 下 `Travel` 已按清醒时间累积困意；API 缺失时保持旧行为。
> 约束：只使用 `VPet.TravelPet.Interface` 的公开接口；**不使用反射、不读旅行存档、不调用 `TravelService` 内部方法**。不要求修改 TravelPet DLC 源码。

---

## 1. 设计定位

现在的接入只解决了“不要互相打断”。要让它看起来像两个系统本来就认识，需要一个玩家能看见、能感知因果的闭环：

> **旅行让人变困 → 困了先去睡 → 帐篷决定这一觉睡得怎么样 → 旅行自动继续 → 旅行中吃喝功能食品又会影响困意 → 旅行手机里始终能看到睡眠状态。**

名字：**「旅途作息」**。
玩家侧只增加一个入口——旅行手机「其他软件」里的 **「睡眠手环」**；其余都是已有的睡眠与旅行行为变得更连贯。

### 目标

1. 玩家在旅行手机里能一眼看到困意、当前是否在旅行/睡觉、下一次可能入睡的时间或状态。
2. 旅行中的昼夜推进、自动睡眠、自动继续旅行有明确且一致的反馈。
3. TravelPet 现有的营具/食物产生与睡眠相关但不破坏平衡的联动。
4. 不新增高频循环、不新增每帧逻辑；只在现有 5 秒 Sleep tick 上工作。
5. 所有 DLC 交互仍只经过 `ITravelPetApi` 公共成员；没有反射回退。

### 非目标（本设计不做）

- 不自动出发、不自动改路线、不自动选事件选项、不自动结算、不绕过 `CanStartTrip`。
- 不读取或修改 `travelpet_save`、银行、物品栏中间状态或 `TravelService` 私有对象。
- 不注册独立的「小睡」按钮/动作（`PhoneAppItem.OnClick` 只有一个点击入口，先用于打开 Sleep 设置）。
- 不增加 Buff、不改变旅行奖励/消耗公式；不把帐篷作为 DLC 内数值的直接修改手段。
- 不增加新的后台线程/DispatcherTimer；仍由现有 `MUItimer`（5 秒）驱动。

---

## 2. 总体结构（三个可独立交付的模块）

| 模块 | 玩家看到什么 | 使用的公共接口 | 依赖新增 API？ |
|---|---|---|---|
| A. 睡眠手环（旅行手机 App） | 手机「其他软件」里多出「睡眠手环」，可看状态/红点，点击打开 Sleep 设置 | `PhoneAppItem`、`RegisterPhoneApp`、`NotifyPhoneAppsChanged`、`UnregisterPhoneApp`、`GetStatus()` | 否 |
| B. 露营安睡（帐篷影响睡眠质量） | 带帐篷睡在旅途上时，睡眠更快恢复；手环显示「露营安睡」 | `GetStatus().Phase/VehicleId/BackpackTools`（`Travelling` 且 Sleep 自己暂停的旅行） | 否（需按公开物品 ID 识别帐篷；可选新 API 替代硬编码） |
| C. 功能饮料的清醒效果（已有耦合的显式化） | 旅行背包自动食用的功能食品会抑制困意；手环显示功能饮料余量/副作用 | 不新增 DLC 调用；使用宿主 `TakeItem` → `Event_TakeItem` 的既有链路 | 否 |

三者都只依赖已实现的 `TravelPetIntegration` 和 `Sleep` 的 5 秒 tick；无事件订阅、无新线程。

---

## 3. 模块 A：旅行手机里的「睡眠手环」

### 3.1 注册数据

在 `Sleep` 首次解析到 `ITravelPetApi` 时调用一次：

```csharp
var app = new PhoneAppItem
{
    Id = "evian.sleep.band",          // 唯一，避免与其他 MOD 冲突
    Title = "睡眠手环".Translate(),      // 2~6 字
    Description = ...,                  // 见 3.3 状态文案
    IconBytes = <embedded Sleep icon>,  // 推荐：把 icon.png 作为 EmbeddedResource，避免路径假设
    AccentColor = "#5B6CCB",            // 或与 Sleep 现有配色统一
    Order = 100,
    BadgeText = null,                   // null = 无角标；"" = 纯红点
    IsVisible = true,
    OnClick = OpenSleepSettings           // 见 3.4
};
travelApi.RegisterPhoneApp(app);
```

- 不是硬依赖：API 为 null / `IsReady=false` 时什么都不做；Sleep 仍可在无 DLC 环境单独使用。
- 注册与后续的 `NotifyPhoneAppsChanged()` 都必须在 UI 线程；Sleep 的 `DispatcherTimer` 回调天然在 UI 线程。
- 图标用嵌入资源（`IconBytes`）最稳；如果不想改项目资源，可用 `IconPath` 指向 `Assembly.Location` 所在 mod 目录的 `icon.png`，但它依赖安装布局，优先级低于内嵌。
- 不增加设置项（默认可显示）；如未来要隐藏，再考虑 `PhoneAppItem.IsVisible`。

### 3.2 刷新时机与生命周期

- 在现有 `MUItimer`（5 秒）里调用 `RefreshTravelPhoneApp()`，**不新增定时器、不订阅 `StateChanged`**。
- 缓存上一次的 `Description` / `BadgeText` / `IsVisible`；只有内容真的变化才调用 `NotifyPhoneAppsChanged()`，避免每 5 秒触发手机 UI 刷新。
- API 引用可能因 DLC 重载/切档变化：每次解析 `DynamicResources[ITravelPetApi.DynamicResourceKey]`，若实例变了：
  1. 用旧实例（如果还可用）`UnregisterPhoneApp("evian.sleep.band")`；
  2. 清空本地“已注册”标记与文案缓存；
  3. 对新实例重新 `RegisterPhoneApp`。
- `Sleep.EndGame()`：调用 `UnregisterPhoneApp`（try/catch），清空引用；现有代码已经在这个方法里停 timer 与清旅行所有权。
- API 缺失/注册失败：不反复创建对象；可每 5 秒重试注册（低开销），失败不抛出到定时器外。
- `Enable == false`（Sleep 总开关关闭）：
  - 若禁用时 timer 停止，手环仍保留最后一次文案会误导；推荐在 `winSetting.Save_Click` 切换 `Enable` 时调用 `RefreshTravelPhoneApp()`：
    - `Enable == false` → `app.IsVisible = false` 或 `Description = "睡眠已关闭（点击打开设置）"` 并 `NotifyPhoneAppsChanged()`；
    - 重新打开 → 可见并刷新。
  - 最简单实现也可在关闭时 `UnregisterPhoneApp`，开启重新注册（注册 API 必须在 UI 线程，`Save_Click` 满足）。
- 每个 5 秒 tick 的 `GetStatus()` 开销可接受（现有设计已每 5 秒读取一次用于决策）；若 DLC 未来提供更好的 `StatusChanged` 事件，再把刷新改为事件驱动即可，不影响接口封装。

### 3.3 文案 / 角标规则

状态优先级从高到低；`Value` 与 `nstate` 是 Sleep 现有字段。

| 条件 | `BadgeText` | `Description` 示例 |
|---|---|---|
| Sleep 被禁用 | `null` | `睡眠已关闭（点击打开设置）` |
| `Main.State == Sleep`（正常/强制睡眠） | `""`（纯红点） | `正在睡觉 · 困意 {Value:0}% · 预计还需约 {time}`；若本次是露营安睡，追加 `｜露营安睡` |
| 旅行中（`Phase` 为 `Travelling`）且 `IsPaused`（被 Sleep 暂停） | `""` | `正在睡觉，旅行已暂停 · 预计约 {time} 后醒来并继续旅行` |
| 旅行中且未暂停，`nstate` 达到 `HSleepy` 或更困 | `""`（红点） | `旅行中 · 困意 {Value:0}%（{状态名}）· 到点会先暂停旅行再睡` |
| 旅行中且未暂停，不困 | `null` | `旅行中 · 困意 {Value:0}%（{状态名}）` |
| 旅行 Idle，`nstate` 为 `NSleep`/`Sleep` | `""` | `困意 {Value:0}%（{状态名}）· 快该睡觉了` |
| 旅行 Idle，其他 | `null` | `困意 {Value:0}%（{状态名}）` |
| API 已经解析但 `!IsReady` / `GetStatus()==null` | `null` | `旅行状态未就绪` |
| 功能饮料余量 `FoodChange >= 1` | 同当前状态 | 先显示当前状态，再追加 `｜功能饮料 ×{FoodChange:0.#}`（见模块 C） |

说明：

- **阈值以现有代码为准**：`StrengthFunction` 在 `Value > 70` 时 `nstate = NSleep`，`AutoSleep` 的 `NSleep` 分支会强制入睡。因此“需要睡觉”的界限是约 70%，不是 90%。睡眠中 `Value <= 5` 才自然醒（`mstate=NSleepy`）。文案中的 `{状态名}` 用现有 `nstate` 枚举映射，不引入新阈值。
- 睡眠剩余时间：`Mode=true` 时按 `remainingHours ≈ Value * SleepHour * qualityFactor / 100` 估算（从当前 `Value` 降到 0；实际唤醒阈值是 5，文案用“约”即可）。`qualityFactor` 见模块 B；`Mode=false` 不估算，显示“正在睡觉”即可。
- 所有中文文案建议同时加入 Sleep 现有 `lang/zh-Hans.lps`、`zh-Hant.lps`、`zh-TW.lps`、`en.lps`（项目当前只跟踪代码，发布目录有 lang；实现前先确认发布资源维护方式）。`BadgeText` 用空串纯红点可避免本地化问题。
- `Description` 只用于说明；**不要**在手环文案里承诺“会自动继续旅行”以外的行为（比如自动开始下一趟）。

### 3.4 点击行为

`OnClick = () => Setting()`，复用现有 `winSetting`（非模态，重复点击置顶）。不在手环内增加“立即睡 / 立即出发”按钮：

- 出发必须由玩家走 DLC 原生流程/`CanStartTrip`，Sleep 不做自动出发。
- 如果想手动让桌宠睡觉，Sleep 现有行为由“到点自动入睡”控制；本设计不引入新的强制动作，避免出现玩家利用 UI 触发自由睡眠的平衡问题。

---

## 4. 模块 B：露营安睡（帐篷 → 睡眠质量）

### 4.1 事实基础（已核对）

- TravelPet 的营具（`Tent`）本来就会随旅行背包生效，跑 `-{体力/饱腹/口渴}` 消耗；`GetStatus().BackpackTools` 在接口模型中定义为“当前旅途背包道具（ID → 数量）”。
- 当前三档帐篷的公开物品 ID：`BasicTent`、`StandardTent`、`AdvancedTent`（来自 DLC `file/travelpet/equipment.lps`；调用 `PauseTrip`/`ResumeTrip`/`GetStatus` 的调用方本来就用这些字符串 ID）。
- 旅行期间睡醒后当前代码会 `ResumeTrip()` 恢复同一趟旅行；睡眠期间旅行暂停，因此帐篷的“旅行消耗”效果此时没有机会生效；把它改成“暂停期间提升睡眠恢复”是自然补偿。

### 4.2 规则

仅在同时满足以下条件时生效：

1. 本次睡眠是 **Sleep 通过 `PauseTrip` 暂停了一趟正在 `Travelling` 的旅行**（即 `pausedBySleep == true`，不是玩家手动暂停、不是 `Story`/`Settlement`）；
2. `Mode == true`（真实模式；`Mode=false` 的困意由宿主体力决定，不参与这条规则，避免凭空改变宿主数值）；
3. Sleep 进入睡眠时，`GetStatus().BackpackTools` 中存在至少一件帐篷；多件时取最高档（虽然同 EquipmentGroup 正常只带一件）。

| 背包中的帐篷 ID | 档位 | 有效 `SleepHour` 系数 `q` | 理论睡眠时长（`SleepHour=8h`，`Value 90→5`） |
|---|---:|---:|---:|
| 无 | — | 1.00 | 6.80 h |
| `BasicTent` | 1 | 0.92 | ≈ 6.26 h |
| `StandardTent` | 2 | 0.84 | ≈ 5.71 h |
| `AdvancedTent` | 3 | 0.75 | ≈ 5.10 h |

- 公式：在 `ChangeStrengthTrue` 的 `State == Sleep` 分支用 `effectiveSleepHour = SleepHour * q` 计算 `delnum = -100 * elapsedHours / effectiveSleepHour`；`FoodChange` 的睡眠分支可按同样系数处理或保持现状（留给实现时确认，别影响 FoodChange 衰减）。
- 该系数只在本次睡眠中有效；醒来（调用 `ResumeAfterSleep` 的三个路径 + `EndGame`）清零，不写入存档、不改 DLC 物品耐久/数量、不跨读档保留。
- 睡眠系数在 `TryPrepareSleep` 成功暂停时确定；`TryPrepareSleep` 失败/没有 API 时不生效（保持旧行为）。
- 重复多件帐篷仅取最高档，不叠加。

### 4.3 防滥用 / 平衡

- 只影响 Sleep 自己的睡眠时长（`Mode=true`），不改变 Travel 的奖励、事件、商店、耐久、结算或属性。
- 帐篷仍按 DLC 的每趟耐久损耗规则消耗；Sleep 不触发也不修改磨损，玩家不能靠睡着“白嫖”帐篷。
- 玩家若把帐篷放在背包又手动暂停旅行再睡觉，不享受加成（只对 Sleep 自己暂停的 `Travelling` 生效）。
- 不叠加多顶帐篷；不因 Quality 改变 `Value` 阈值或取消 FoodChange 副作用。
- 数值初期可按表固定（无设置项），观察实际平衡后再调；不要引入可叠加的 Buff 或常驻乘区。

---

## 5. 模块 C：功能饮料的清醒效果（把已有耦合做成可见设计）

### 5.1 已存在的链路（已核对）

1. TravelPet 的 `AutoEatBackpackFoods` 会在属性偏低时从旅途食物背包自动吃食物，最终调用宿主 `MW.TakeItem(food)`（`VPetTravelHost.ConsumeFood` → `mw.TakeItem`）。
2. 宿主 `MainWindow.TakeItem(Food)` 末尾触发 `Event_TakeItem?.Invoke(item)`（宿主 `MainWindow.cs:982`）。
3. Sleep 在 `LoadPlugin` 中订阅 `MW.Event_TakeItem += MTakeItemEvent`，对 `food.Type == Food.FoodType.Functional` 计算 `FoodChange += normalizedStrength`（`Sleep.cs:279-294`）。
4. `ChangeStrengthTrue` 的清醒分支已用 `FoodChange` 抵消困意增量并让 `FoodChange` 衰减；过量时 `Punish` 扣健康并说“是不是摄入太多功能性产品”。

也就是说，**旅行自动补给功能食品 → 功能饮料提神/过量副作用**已经存在，本设计只需要把它变成玩家看得见的反馈，不重复实现。

### 5.2 设计

- 在「睡眠手环」的 `Description` 中，若 `FoodChange >= 1`，追加 `功能饮料 ×{FoodChange:0.#}`；`FoodChange` 每 5 秒由 `Punish` 衰减，文案变化时再 `NotifyPhoneAppsChanged()`，不额外写通知。
- 可在 Sleep 的对话文本中将“旅行背包补给”纳入已有的 `FoodErr` 提示（复用现有 `"感觉有点不舒服，是不是摄入太多功能性产品了".Translate()`），不需要新机制。
- 不在本设计中新增自动吃功能饮料的行为；由 Travel DLC 的原有自动补给逻辑决定吃什么。若 DLC 不自动吃、玩家手动喂也能触发同一条现有链路。
- 可选（也适合放到后续）：在手环 tooltip 里显示 `FoodChange` 的正常范围/过量的健康风险。不要向玩家承诺“功能饮料能防止自动睡着”——它只是降低困意积累速度，`Value` 到达阈值仍会触发入睡。

---

## 6. 数据流与状态（实现视图）

现有 `TravelPetIntegration` 保持并扩展以下状态：

```text
ITravelPetApi? api (每次从 DynamicResources 重新解析，不长期缓存)
bool pausedBySleep            // 已存在：这次睡眠是否由 Sleep 暂停了旅行
string? pausedTripId          // 已存在
object? pausedSave            // 已存在：GameSavesData 引用，防切档误恢复
float travelSleepHourFactor    // 新增：本次睡眠的 q（默认 1.0）
TravelSleepContext? lastSleepContext // 新增可选：车辆/地区/帐篷档位，用于文案
PhoneAppItem? sleepApp         // 新增：已注册的 App 对象
string? lastAppDescription, lastAppBadge
bool sleepAppRegistered
```

数据来源全部公开：

- `GetStatus()` → `Phase`、`IsPaused`、`TripId`、`BackpackTools`、`VehicleId`、`VehicleName`、`RegionName`、`PlanetName`、`RemainingSeconds` 等。
- `RegisterPhoneApp` / `NotifyPhoneAppsChanged` / `UnregisterPhoneApp` 管理手环。
- 不需要 `GetCatalog()`（除非手环要显示更丰富的地区/载具名；`GetStatus` 已有 `VehicleName`/`RegionName`/`PlanetName`）。
- 不需要 `GetShopItems()`、`GetPreparedBag()`、`GetStoryState()` 等。

流程：

```text
MUItimer (5s, UI)
  ├─ 更新睡眠数值 / AutoSleep（已有）
  │     └─ 将要入睡 → TryPrepareSleep()
  │            → api.GetStatus()
  │            → 运行中的 Travelling/Story？→ PauseTrip("正在睡觉".Translate())
  │            → 成功且 Phase==Travelling → travelSleepHourFactor = TentFactor(BackpackTools)
  │            → 失败 → return（不睡，下个 tick 重试）
  ├─ 醒来路径 → ResumeAfterSleep()（已有）
  │            → 验证 TripId/存档/仍暂停 → ResumeTrip()
  │            → 清空所有权与 travelSleepHourFactor
  ├─ ResumeAutomationAfterSleep() 守卫（已有：旅行运行中不恢复日程/AutoWork）
  └─ RefreshTravelPhoneApp()   // 新增，UI 线程，仅在文本/角标变化时 Notify
         → 读取当前 Value/nstate/Main.State/FoodChange + api.GetStatus()
         → 组装 Description / BadgeText / IsVisible
         → Register / Notify / Unregister
```

所有新状态都是运行时状态，**不新增存档 key**。

---

## 7. 公共接口映射与新增 API 评估

### 7.1 现有接口已足够实现什么

| 需求 | 接口 |
|---|---|
| 在旅行手机显示 Sleep 入口 | `ITravelPetApi.RegisterPhoneApp(PhoneAppItem)` |
| 更新角标/描述/显示状态 | `NotifyPhoneAppsChanged()`（同一 App 对象或同 Id 覆盖） |
| 移除入口 | `UnregisterPhoneApp("evian.sleep.band")` |
| 查询旅行状态、阶段、背包 | `GetStatus()` |
| 暂停/恢复、所有权判断 | `PauseTrip` / `ResumeTrip` / `GetStatus`（已有集成） |
| 识别帐篷 | `GetStatus().BackpackTools` 的公开物品 ID（`BasicTent`/`StandardTent`/`AdvancedTent`） |

**无需反射也无需扩展接口即可完成 A + B + C。** 连接口里现成的 `StateChanged`/`ReturnedToIdle` 事件也可以不订阅：5 秒轮询对本设计足够，且避免线程/卸载订阅风险。

### 7.2 进一步接口化（非必需，属于“如果补充什么 API 可避免硬编码/未来反射”）

这些不是本次实现的阻塞项，按价值排序：

1. **`TravelRestContextSnapshot GetSleepContext()`**（或 `GetStatus()` 加字段）：
   - `int RestQualityLevel`（0=无，1~3=帐篷档）
   - `string? TentItemId`
   - `double? SleepDurationMultiplier`（可选，让 DLC 决定系数而不是 Sleep 硬编码 0.92/0.84/0.75）
   - 这样 Sleep 不必硬编码帐篷 ID 或档位数值；DLC 以后新增/改名帐篷时无需改 Sleep。当前无此 API 时用公开物品 ID 作为内容契约，失效时自动退回 `q=1`。
2. **`PauseResult PauseTripForActivity(string owner, string reason, out string pauseToken)` + `ResumeTripOwned(string pauseToken)`**：
   - 将“是否由我暂停”的原子所有权交给 DLC，消除 `GetStatus` 预检查与 `PauseTrip` 之间的竞态；也可以提供一个稳定的暂停原因代码，而不是比较本地化文本。当前实现用 `pausedBySleep` + `TripId` + 存档引用已能避免误恢复，不加也能工作。
3. **`event Action<TravelStatusSnapshot>? StatusChanged` / `RestQualityChanged`**：
   - 手环可以即时刷新、无需 5 秒轮询；若未来 Sleep tick 改为更长或在 App 里加实时倒计时，更有价值。当前轮询开销可忽略。
4. **把帐篷/营具的休息档位做成公共常量/枚举**（例如 `TravelItemIds.Tent.*` 或 `RestQuality` 查询）：
   - 避免字符串 ID 常量散落在第三方 MOD 中；不需要反射。

若以后有人想直接读 `VPetTravelHost` / `TravelService` / `GameSavesData["travelpet_save"]` 来获取这些信息，那才是需要反射且应被拒绝的路径——应把需求反馈为上述公共 API，而不是在 Sleep 侧加反射。

---

## 8. 边界情况与失败策略

| 场景 | 设计行为 |
|---|---|
| 无 DLC / API 未注册 / `!IsReady` | 不注册手环；露营加成不生效；不改原有睡眠；无异常、无反射 |
| API 解析后又被替换（DLC reload） | 旧实例 `UnregisterPhoneApp`（忽略失败）→ 清缓存 → 用新实例重新注册；不把旧 `PhoneAppItem` 挂到新 API |
| `RegisterPhoneApp` 抛异常 | 捕获并 Trace，每 5 秒低频重试；不影响睡眠主循环；失败不重复创建多个 App |
| `NotifyPhoneAppsChanged` 抛异常 | 捕获；下一次文案变化再试；不进入 `MUItimer` 的异常路径 |
| `GetStatus()` 返回 null / 抛异常 | 手环显示“状态未就绪”，不清除睡眠；露营系数不生效 |
| 玩家手动暂停旅行 | `pausedBySleep=false`，不享受露营加成、醒来不自动继续；手环显示已暂停（原因来自 status.PauseReason） |
| Sleep 暂停 `Story` 阶段（不是 `Travelling`） | 仍正常 Pause/Resume（既有规则）；不应用帐篷系数（只在 `Travelling` 生效） |
| 切档/读档在睡眠中 | 既有 `pausedSave` 引用比较阻止误恢复；睡眠系数/手环缓存清空；新存档重新解析 `GetStatus` |
| 睡眠中玩家手动继续了旅行 | 既有 `IsPaused` 检查 → 不再次 Resume；露营系数在醒来时清掉；手环更新为旅行中 |
| `ResumeTrip` 失败 | 既有行为：清所有权，不重试；手环显示仍暂停（原因来自 DLC）；用户可手动继续 |
| 回城/结算/Idle | 清露营系数；手环回到普通困意状态；不自动开始下一趟 |
| Sleep `Enable=false` | 5 秒 tick 可能停止；手环在 `winSetting` 的保存回调里隐藏/显示并通知；不留下误导的“正在睡觉”文案 |
| 多个帐篷 / 未知帐篷 ID | 取已知最高档；未知 ID 不影响；没有已知帐篷则 `q=1` |
| 物品耐久耗尽的帐篷仍在背包？ | 规则只看 DLC `BackpackTools` 的当前快照；如果 DLC 把耗尽物品保留在背包中，仍可能享受加成。若联调发现状态如此，由 DLC 在快照中过滤（或新增 `TentUsable` 字段），Sleep 不读内部耐久数据 |
| 性能 | 只在现有 5 秒 tick 里做几次字典查询和文本拼接；文案/角标未变时不调用 `NotifyPhoneAppsChanged`；无事件订阅风暴、无新线程 |

---

## 9. 测试与验收

### 9.1 逻辑测试（假 `ITravelPetApi`，无真实 DLC）

在现有 `TravelPetIntegration` 测试上增加：

- 手环注册：
  - 第一次拿到 API 时 `RegisterPhoneApp` 只调一次，Id = `evian.sleep.band`；
  - 无 API 不注册；`EndGame` 调用 `UnregisterPhoneApp`；
  - Description/Badge 变化 → 只调用一次 `NotifyPhoneAppsChanged`；内容不变 → 不调用；
  - API 实例更换 → 旧 API Unregister + 新 API Register；
  - 注册/通知抛异常 → 不向外抛，下一个 tick 可重试。
- 露营系数（`TentFactor`）：
  - 无帐篷 → 1.0；Basic/Standard/Advanced → 0.92/0.84/0.75；
  - 多个取最高；未知 ID 忽略；
  - 仅 `Phase==Travelling` 且 `pausedBySleep==true`、`Mode==true` 时应用；`Story` / 已暂停 / 手动暂停 / `Mode=false` → 1.0；
  - `ResumeAfterSleep` 和外部停止时清零。
- 文案生成（把组装逻辑提取成纯函数便于断言）：
  - 采样 `Value` 与 `nstate`：HSleepy/NSleep/Sleep、`Main.State==Sleep`、旅行暂停、旅行未暂停、Idle、`Enable=false`、`FoodChange>0`；
  - 不要求 UI 精确像素，只校验包含/不包含关键字段。
- 既有 44 项暂停/恢复所有权测试继续全部通过；确保新字段不改变原逻辑。

### 9.2 构建与发布

- Release 构建（当前为 .NET 10 目标）0 错误；输出包含 `VPet.TravelPet.Interface.dll`。
- 发布到 `mod\9007_Sleep\plugin` 时，`Sleep.dll` 与 `VPet.TravelPet.Interface.dll` 同在；不把 `VPet-Simulator.*.dll` 等宿主依赖拷进插件目录造成加载冲突。
- 记录新 `Sleep.dll` 的 SHA256 和安装前备份位置（与上次部署流程一致）。

### 9.3 真实联调验收（DLC 实现并注册 `ITravelPetApi` 后）

1. 打开旅行手机 →「其他软件」应出现「睡眠手环」，图标/标题正常，无异常日志。
2. 普通状态下点击手环 → Sleep 设置窗口打开/置顶；关闭后再次点击正常。
3. 困意达到阈值/进入睡觉 → 手环角标出现红点，Description 显示正在睡觉；文案只在变化时刷新。
4. 旅行出发（Travelling）→ 手环显示旅行中；睡意达阈值时自动 `PauseTrip`，旅行动画暂停；手环/手机显示睡眠状态。
5. 背包中带 `BasicTent`/`StandardTent`/`AdvancedTent` 时，睡眠持续时间按系数缩短（`Mode=true`、真实 `SleepHour` 写日志验证），醒来自动 `ResumeTrip`；无帐篷按原时长；仅 `Story`/手动暂停不触发。
6. 背包中带功能食品并由旅行自动吃掉时，`FoodChange` 在手环显示、困意增量被抵消，过量仍触发原有健康惩罚（不应额外双倍扣）。
7. 睡眠期间手动继续旅行/切档/DLC 重载/退出游戏：不误恢复、手环不会残留旧存档状态；重载后重新注册手环。
8. 关闭 Sleep 开关：手环状态更新为关闭或隐藏；重新打开恢复。
9. 无 DLC/旧版 DLC：无手环、不报错、原 Sleep 行为完全一致。
10. 资源：长时间挂机（旅行或睡眠）CPU 与改动前同一量级；5 秒 tick 只做有限次字典/字符串操作，无反复 `NotifyPhoneAppsChanged`。

---

## 10. 分阶段实施建议

| 阶段 | 内容 | 风险/依赖 |
|---|---|---|
| **P0（可立即做，公共接口已具备）** | 睡眠手环：注册/刷新/点击打开设置/角标；`EndGame` 注销；文案纯函数；测试 | 需要手环图标资源与本地化文件；不影响数值 |
| **P1（可立即做，公共接口已具备）** | 露营安睡：`BackpackTools` 帐篷档识别、`SleepHour` 系数、醒来清零、测试 | 硬编码公开物品 ID；DLC 若改 ID 仅失去加成，不崩 |
| **P2（可立即做）** | 功能饮料余量的手环展示、Prompt/日志一致性；确认自动补给链路无重复计数 | 纯展示，不改旅行数值 |
| **P3（可选，依赖 DLC 新 API）** | `GetSleepContext` / 稳定暂停所有权 token / `StateChanged` 事件；把硬编码帐篷 ID 与固定系数移回 DLC 定义 | 需要 TravelPet/Interface 升级，不阻塞 P0~P2 |

建议先交付 P0，让玩家看到“睡眠手环”后，再做 P1 的露营加成（因为它会改变 Sleep 的数值行为，需在真实 DLC 上观察平衡）。所有阶段都不需要反射 TravelPet。

---

## 11. 待与 DLC 侧确认的问题

1. `GetStatus().BackpackTools` 是否按接口文档包含当前旅途背包里的帐篷（包含正在生效、尚未归还的营具）？是否会在耐久耗尽后仍然列出该物品？
2. `PhoneAppItem` 是否必须保持注册时的对象引用才能用 `NotifyPhoneAppsChanged` 更新？是否可以在注册后修改同一个对象并通知？（接口文档倾向“修改已注册对象后通知”，实现应按此做并用假 API 验证）
3. `RegisterPhoneApp` 在 `IsReady` 为 false / 存档切换期间调用是否安全？若只能在存档就绪后调用，Sleep 需等 `api.IsReady==true` 再注册。
4. DLC 的暂停原因 `PauseTrip("正在睡觉")` 是否会被界面原样显示？手环描述里的“旅行已暂停”以 `GetStatus().IsPaused` 为准，不依赖翻译文本。
5. DLC 是否会在后续版本中提供休息质量/具名帐篷/所有权令牌 API（P3）；若提供，本设计可直接切换到新字段而不改交互逻辑。

---

## 12. 结论

「旅途作息」把 Sleep 与 TravelPet 的交互从“能共存”提升为可感知的双向体验：

- **可见**：旅行手机里的睡眠手环、红点和状态文案；
- **有因果**：旅行消耗清醒时间 → 到点自动暂停旅行睡觉 → 露营帐篷让这一觉更有效 → 醒来自动继续；
- **有边界**：功能饮料只延续已有清醒/副作用逻辑并显示余量；不自动出发、不碰旅行奖励、不读内部数据；
- **可实施**：A/B/C 三块都能在当前 `ITravelPetApi` 下用零反射完成；新增 API 仅用于消除硬编码和竞态，不是前置条件。
