# Sleep 插件 × 旅行桌宠（TravelPet）DLC 冲突排查报告

> 编写时间：2026-12-21（Asia/Shanghai）
> 用途：给后续接手的 AI / 开发者复核。本文所有结论均标注“已核对”或“待验证”，请勿把推断当成已复现事实。
> 本次没有修改任何仓库源码，也没有对运行中的 VPet 做 CPU 采样。

---

## 0. 一句话结论

**Sleep 与 TravelPet 存在真实的“主状态所有权 / 持续活动互斥”冲突，但没有发现会使 CPU 持续打满的自激循环。**

- 已核对：Sleep 会在旅行进行中直接写 `Main.State = Sleep` 并播放睡眠动画；TravelPet 会把 `Sleep` 识别为冲突并暂停旅行、停掉旅行动画。旅行不会自动恢复，需要玩家手动点“继续旅行”。
- 已核对：Sleep 醒来后只要 `Main.State != Sleep` 就恢复它之前停掉的 `ScheduleTask` 与 AutoWork。旅行仍处于暂停/未恢复状态时，这一步可能重新启动工作/学习，与旅行再次冲突。
- 已核对：Sleep 的 `Mode=true`（真实睡眠模式）下，`Travel` 状态没有对应的困意推进分支，困意值在旅行中冻结。
- 已核对：双方所有定时器都很轻（Sleep 5 秒一个 `DispatcherTimer`；Travel 1 秒一个 `DispatcherTimer`，暂停后 `Tick` 提前 return）。没有发现两边互相触发的持续循环。
- 已核对：旅行暂停时 TravelPet 会主动 `Player.Stop()`，并移除 TravelSceneHost 的图层、悬停 50ms 计时器、场景 100ms 随机计时器。暂停会降低渲染负载，而不是升高。
- 更可能的 CPU 来源（待运行时验证）：① DLC 旅行动画本身的渲染成本（DLC 自己的实测报告有数据）；② 宿主每次 `GraphDisplay` 切换都会 `Task.Run(GC.Collect)`，入睡/醒来/恢复旅行时切换图层会触发瞬时 GC 峰值，并重新加载动画帧缓存；③ 宿主为新 DLC 加的每小时 `TravelShowAsync` 在 `Main.IsIdel == false`（睡眠、旅行都算）时不断保留等待中的 `Task`，长期睡眠/旅行后会堆积，醒来时集中触发。

---

## 1. 排查范围与代码基线

### 1.1 仓库

| 角色 | 路径 | HEAD | 工作区状态（2026-12-21） |
|---|---|---|---|
| 当前插件（Sleep） | `G:\Code\Vpet\VPET-Sleep` | `8b960e2`（2026-08-22，重构 SpeakStateAsync / LLM） | `test/Sleep.cs` 有未提交改动：删除了 LLM 返回异常时抛异常的 2 行；其余干净 |
| 宿主 VPet | `G:\Code\Vpet\Vpet\VpetMain` | `74f9e672`（2026-12-07，修复说话偶发不显示文本框） | 有未提交修改：`CoreMOD.cs`、`WorkshopProbablyCheck.cs`、`WorkshopVerificationClient.cs`、`Resources.Designer.cs`（都是 MOD 扫描/DEBUG 信任相关，与本次冲突无直接关系），另有一个未跟踪的 `mod/1350_桌宠钓鱼日记` |
| 旅行 DLC | `G:\Code\Vpet\VPet.TravelPet` | `772808c`（2026-12-21，Add planet map icons and garden room shell） | 干净 |

### 1.2 当前安装的 VPet（供对比，不是主要分析对象）

- 安装目录：`G:\SteamLibrary\steamapps\common\VPet`
- `VPet-Simulator.Windows.dll` / `VPet-Simulator.Core.dll` / Interface 均为 2026-12-21 12:20 左右的构建；源码仓库 HEAD 只到 2026-12-07。**安装版宿主可能包含仓库 HEAD 之后或未提交的代码，未反编译核实。**
- `mod\9007_Sleep\plugin\Sleep.dll`：35328 字节，2026-09-13 00:15:34，与 `VPET-Sleep\test\bin\Release\net8.0-windows\Sleep.dll` 一致。
- `mod\1004_DLC_TravelPet\plugin\VPet.TravelPet.dll`：2173152 字节，2026-12-21 12:20:40；仓库 `1004_DLC_TravelPet\plugin\VPet.TravelPet.dll` 是 2432512 字节，13:40:40。**两者大小不同，未反编译确认是否同一构建。**
- 已读当前存档（2026-12-21 13:51 的 `Saves\Save_149981.lps`）的 Sleep 设置：`Mode=True`、`AwakeHour=16`、`SleepHour=8`、`Value≈58.84`、`Enable=True`、`LLMEnable=True`。说明强制睡眠（Mode）逻辑是实际开启的。
- 安装目录中**没有 VPetLLM 插件文件夹**；Sleep.dll 对 `VPetLLM` 有硬引用（`Private=false`）。`RefreshLLMAvailability()` 里 `MW.TalkBoxCurr?.APIName` 不是 `VPetLLM` 时 `LLMCheck=false`，随后 `LLMEnable=false`。正常路径不会进入 LLM 请求；极端情况下 JIT 解析 `global::VPetLLM.VPetLLM` 抛异常会被 `SpeakStateAsync` 的 catch 捕获并回退到普通 Say。**这一点不是 CPU 问题的候选，仅记录以免后续 AI 被 `LLMEnable=True` 误导。**

### 1.3 编译期 API 兼容性（已核对，无问题）

Sleep.csproj 引用 NuGet `VPet-Simulator.Core 1.1.0.66` 与 `VPet-Simulator.Windows.Interface 1.1.0.66`，不是直接引用宿主源码。
用 PE 元数据读取 `~/.nuget/packages/vpet-simulator.core/1.1.0.66/lib/net8.0/VPet-Simulator.Core.dll`：

```
Main+WorkingState:
  Nomal = 0
  Work  = 1
  Sleep = 2
  Travel = 3
  Empty = 4
```

与当前宿主 `MainLogic.cs` 的枚举完全一致，**不存在 Sleep 插件按旧枚举值把 Sleep 写成 Travel 的 ABI 问题**。
（历史上 `WorkingState` 确实有 `Travel` 成员，不是 DLC 新插入改变序号的；`git log -S` 显示它早已存在。）

---

## 2. 已核对的事实（按调用链）

### 2.1 Sleep 的定时器与状态写入

文件：`G:\Code\Vpet\VPET-Sleep\test\Sleep.cs`

| 位置 | 事实 |
|---|---|
| L240–247 | `LoadPlugin()` 创建单个 `DispatcherTimer mUItimer`，Interval = 5 秒；`Tick += MUItimer` 和 `Tick += MTexttimer`；`Enable` 时 Start。 |
| L295–314 | `MUItimer` 依次：`ChangeStrengthTrue` 或 `ChangeStrength` → `SleepyChangeUI` → `StrengthFunctionUI`（`StrengthFunction(0.05)` + `AutoSleep()`）→ `SynchronizeAutomationForSleep()` → `Punish()`。 |
| L350–376 | `MTexttimer` 负责困意状态对话的节流（TextNum/ERRNUM），不是高频路径。 |
| L527–575 | `ChangeStrengthTrue`（`Mode=true`）：只处理 `Nomal` / `Sleep` / `Work`（且 Work 分 Play/非 Play）；**没有 `Travel` 分支**，`delnum` 保持 0，`Value` 在 Travel 状态不推进。 |
| L620–624 | `StrengthFunctionUI` 每 5 秒调用 `AutoSleep()`。 |
| L626–683 | `SynchronizeAutomationForSleep()`：`State == Sleep` → `PauseAutomationForSleep()`（停 ScheduleTask、禁用 AutoWork）；否则无条件 `ResumeAutomationAfterSleep()`。 |
| L637–658 | `PauseAutomationForSleep()`：仅当 `!schedulePausedBySleep && MW.ScheduleTask.IsOn` 才 Stop 并置标志；反射找 `PluginName == "AutoWork"` 的插件，若其 `Set.Enable == true` 则置 false 并记录。 |
| L660–683 | `ResumeAutomationAfterSleep()`：若 `schedulePausedBySleep` → `MW.ScheduleTask.Start()`；若 `autoWorkPausedBySleep` → `Set.Enable = true` 并反射调用 `autowork_origin()`。**没有检查 `Main.State` 是不是 Nomal，也没有检查是否有正在暂停的旅行。** |
| L842–861 | `AutoSleep()`：`nstate == NSleep` 且 `Main.State != Work && != Sleep` → `sleeperr++`；若 `sleeperr >= 3` 置 `SleepErrState=true`（失眠状态，不再入睡）；否则 `MW.Main.State = WorkingState.Sleep; MW.Main.DisplaySleep(true); nstate = State.Sleep;`。**Travel 不在排除项中。** |
| L863–885 | `nstate == Sleep` 且 `State != Sleep`：若 State==Work 先 `MW.Main.WorkTimer.Stop()`；同样直接设 `State = Sleep` + `DisplaySleep(true)`。Travel 同样不排除。 |
| L887–916 | 醒来逻辑：`mstate == NSleepy` 且 `Main.State == Sleep` → 设 `State = Nomal`、`DisplayCEndtoNomal("sleep")`；`mstate == LSleepy` 时以 10% 概率醒来。 |

> 注意 `sleeperr` 只有在 `MTexttimer` 的 `ERRNUM` 每 200 个 tick（约 1000 秒）重置时才会归零。如果 `Main.State` 在三次连续 tick 中被外部改回非 Sleep，Sleep 会进入 `SleepErrState`（失眠），反而不再入睡。这是可能表现为“睡一半不睡了”的一条边缘路径，但需要运行时有外部频繁改回状态；按当前 Travel 代码没有持续改回的证据。

### 2.2 TravelPet 的冲突检测与暂停

文件：`G:\Code\Vpet\VPet.TravelPet\VPet.TravelPet\...`

| 位置 | 事实 |
|---|---|
| `Services\VPetTravelHost.cs:69–75` | `TravelConflict` 把 `Main.WorkingState.Sleep` 映射为 `"正在睡觉".Translate()`；Nomal/Travel → null；Work → `"正在{工作名}"`；其他 → 通用冲突文本。 |
| `Services\VPetTravelHost.cs:76` | `PrepareTravel()` 只做 `mw.ScheduleTask.Stop()`。 |
| `Services\TravelActivityController.cs:14–34` | 构造时订阅 `main.GraphDisplayHandler += GraphDisplayed`、`main.TimeUIHandle += CheckActivity`、`main.FunctionSpendHandle += RecoverHouse`。`GraphDisplayed` 用 `Interlocked.Exchange(ref queued,1)` 去重后 `BeginInvoke(CheckActivity)`；`CheckActivity` 调 `service.CheckActivity()`。 |
| `Services\TravelService.cs:885–897` | `CheckActivity()`：`IsActive && host.TravelConflict != null` 时，未暂停则 `Pause(conflict)`；已暂停但 `Trip.PauseReason != conflict` 则只改 `PauseReason` 并 `Persist()`。两者相等时完全不做事。 |
| `Services\TravelService.cs:849–858` | `Pause()`：写 `Trip.PausedUtc`、`PauseReason`，记日志、`Persist()`，再触发 `Paused` 事件。 |
| `Services\TravelService.cs:860–883` | `Resume()`：先检查 `host.TravelConflict`，有冲突就 `throw InvalidOperationException("{0}，请先结束当前活动再继续旅行。")`；通过后 `PrepareTravel()`（再次 Stop ScheduleTask），整体平移所有旅行时间戳。 |
| `Services\TravelService.cs:901–924` | `Tick()` 开头 `CheckActivity()`；`t == null || IsPaused` 时直接 `return`（暂停状态下唯一开销是 CheckActivity）。 |
| `Services\TravelService.cs:2644–2647` | `Persist()` = `WriteSave()`（把整个 TravelSave 序列化进 `GameSavesData["travelpet_save"]`） + `Changed?.Invoke()`。不是每个 tick 都调用；只在状态/事件变化时调用。 |
| `Services\TravelDisplayController.cs:33–85` | `Refresh()` 订阅 `service.Changed`。`paused` 即 `service.IsPaused`；暂停分支（L43–48）先 `Player.IsPaused = false`，若 `Player.IsPlaying` 则 `playbackVersion++` 并 `Player.Stop()`，然后 `return`。 |
| `Views\TravelScenePlayer.cs:458–464` | `Stop()` = `Reset()`（取消 token、`timer.Stop()`、`StopClips()`、清空 canvas、`host?.ClearSubjects()`）+ `scene=null` + `host?.Dispose()`。 |
| `Views\TravelSceneHost.cs:190–211` | `Dispose()`：`hover.Stop()`（停 50ms 计时器）、移除 `backViewport/frontViewport/hover.Viewport`、清除 subjects、退订 `GraphDisplayHandler`、恢复 `DisplayTravel`、`if (main.State == WorkingState.Travel) main.State = previousState;`，必要时 `main.DisplayToNomal()`。 |
| `Views\TravelSceneHost.cs:65–99` | `Attach()` 在 `!active` 时：`previousDisplay = main.DisplayTravel; previousState = main.State; ... main.State = Main.WorkingState.Travel; active = true;`。**无条件覆盖当前 State（包括 Sleep/Work）。** |
| `Views\TravelScenePlayer.cs:59–60, 209–228` | 场景随机前景用 100ms `DispatcherTimer`；只在 B 阶段 `timer.Start()`；`Stop()/Reset()` 时 `timer.Stop()`。 |
| `Views\HoverExpansionIndicator.xaml.cs`（HoverExpansionHost） | 50ms `DispatcherTimer` 负责悬停展开；`Stop()` 时停表并退订所有 host/indicator 事件。 |

### 2.3 冲突链 1：旅行中被强制睡觉

已核对的可达路径：

1. 玩家从地图出发 → `TravelService.Start()` 进入 `TravelState.Travelling`；`TravelDisplayController.Refresh()` → `Player.PlayDeparture(...)`（异步）。
2. 动画帧就绪后 `TravelScenePlayer.PlayPhase` 的 `BeginPhase()` → `TravelSceneHost.Attach()` → **`main.State = WorkingState.Travel`**。
3. Sleep 的 5 秒 tick：`StrengthFunction(0.05)` 根据 `Value` 计算 `nstate`。`Mode=true` 时 `Value` 在 Travel 中冻结（没有 Travel 分支），因此：
   - 出发时 `Value` 已经在 90 以上（NSleep/Sleep 区），下一次 5 秒 tick 就会触发 `AutoSleep` 强制入睡；
   - 出发时 `Value` 在 90 以下，则在旅行全程**不会变得更困**（缺陷，但不直接导致暂停）。
   - `Mode=false` 时 `Value = 100 - StrengthNow/StrengthMax*100`，旅行/自动进食等会改变 Strength，可能跨过阈值。
4. `AutoSleep` 看到 `nstate == NSleep`（或 `Sleep`）且 `main.State == Travel`（不是 Work/Sleep）→ `main.State = Sleep; main.DisplaySleep(true)`。`DisplaySleep(true)` 在宿主 `MainDisplay.cs:350–362` 里再次设 `State = Sleep` 并 `Display(Sleep, A_Start, DisplayBLoopingForce)`。
5. `Display(Sleep A_Start)` 触发 `GraphDisplayHandler` → `TravelActivityController.GraphDisplayed` 入队 `CheckActivity` → `TravelConflict` 命中 `"正在睡觉"` → `Pause()` → `Changed` → `TravelDisplayController.Refresh()` 暂停分支 → `Player.Stop()` → `TravelSceneHost.Dispose()`。
6. 结果：主状态是 Sleep、睡动画正在播放、旅行处于 `Trip.PausedUtc != null`（暂停原因“正在睡觉”）、旅行动画与场景层级已清掉。**旅行不会自动恢复**，玩家需要在旅行手记点继续（`Views\winGalGame.xaml.cs:2342` 的 `PauseClicked`：`if (service.IsPaused) service.Resume()`）。
7. 醒来由 Sleep 的 `mstate == NSleepy` 分支（`Value <= 5`）触发：`State = Nomal; DisplayCEndtoNomal("sleep")`。醒来后 Travel 仍是暂停态。

这是“设计上允许的互斥”（DLC README 明确写旅行与睡眠互斥），但 Sleep 通过直接写 `Main.State` 的方式进入，宿主没有统一仲裁，所以这里存在实际的状态所有权冲突。

### 2.4 冲突链 2：醒来恢复自动化与旅行抢状态

- `SynchronizeAutomationForSleep()` 每 5 秒执行；只要 `Main.State != Sleep` 就调 `ResumeAutomationAfterSleep()`。
- `ResumeAutomationAfterSleep()` 不看 `Main.State` 是否为 `Nomal`，也没有“旅行是否仍在进行/暂停”的判断。
- 实际可达性要分两种（不要笼统说“必然触发”）：
  a. **AutoWork（更直接）**：旅行中被 Sleep 拉入睡眠时，`PauseAutomationForSleep()` 若发现 `AutoWork.Set.Enable == true` 会置 false 并记住 `autoWorkPausedBySleep = true`；醒来同一 tick 内 `ResumeAutomationAfterSleep()`（此时 `Main.State` 已是 Nomal）会无视旅行仍在暂停，重新置 `Enable = true` 并反射调用 `autowork_origin()`，可能立刻启动工作/学习。注意 AutoWork 在 `LoadPlugin()` 里会把 `Set.Enable = false` 重置，**需要用户本次启动后在插件里手动开过**才为 true；安装目录已有 `9005_AutoWork`，当前存档/插件存档不能证明运行中为 true。
  b. **ScheduleTask（取决于标志）**：只有 `schedulePausedBySleep == true` 才会 `MW.ScheduleTask.Start()`（宿主 `ScheduleTask.cs:313–318`）。通常旅行 `Start()` / `Resume()` 已通过 `PrepareTravel()` 调 `ScheduleTask.Stop()`（IsOn=false），Sleep 在旅行中入睡时看到 IsOn=false，不会置位该标志，所以**常规情况下不会重启日程**。但如果该标志在本轮睡眠前已为 true（例如 Sleep 刚在旅行开始前停过日程、用户在其下一轮 5 秒 tick 前出发；或读档等异常时序），醒来时 `Start()` 会 `StartWork()` → `MW.Main.StartWork(...)` → `WorkTimer.Start(work)`（宿主 `WorkTimer.xaml.cs:218–235`）把 `State` 设为 Work → Travel 的 `CheckActivity` 会把暂停原因改为“正在工作……”并 `Persist()`。
  c. 若日程在旅行中早已被 `PrepareTravel()` 停掉且标志为 false，则不会触发 Start；这条路径取决于用户状态，不是必然。
- 影响：功能上“旅行暂停 → 自动开始工作/学习 → 旅行继续被挡住”，用户体感是两个 MOD 互抢；**不是持续 CPU 路径**。

### 2.5 冲突链 3（边缘）：TravelSceneHost.Attach 盲写 State

- `Attach()` 保存 `previousState = main.State` 后无条件 `main.State = Travel`。
- 如果恰好在 Sleep 已设 `State=Sleep`、或 Work 状态时动画帧才准备好，`Attach` 会把 State 抢回 Travel。
- 可能发生的时序：存档恢复一个未暂停的旅行 → `LoadTravelState` 里 `TravelDisplayController` 构造时 `Refresh(true)` → `StartLoop` → 准备动画帧需要时间；期间 Sleep 5 秒 tick 把 State 设成 Sleep；随后动画就绪 `BeginPhase → Attach` 改写为 Travel。下一次 Sleep tick 又会写 Sleep；然后 `CheckActivity` 暂停旅行、`Dispose()` 里 `main.State` 已是 Sleep 所以不会恢复 `previousState`（`previousState` 此刻是 Sleep），最终停在 Sleep。**流程能收敛，但说明两边都在抢同一个字段，且会把 Sleep 的状态覆盖。**
- 反过来，暂停发生正常情况下 `Dispose` 不会把 `Sleep` 改成 `previousState`，因为 `if (main.State == Travel)` 不成立；这一点是对的。
- 未发现由此产生“每 5 秒反复 Attach”的路径：`Attach` 只在开始/继续旅行时 PlayPhase 的 `BeginPhase` 里调用；`TravelService.Resume()` 要求无冲突，旅行暂停后不会自动 Resume。

---

## 3. 为什么代码上不像会 CPU 持续激增

### 3.1 定时器与循环成本

- Sleep：只有一个 `DispatcherTimer` 5 秒，两个同步处理器。没有 `while(true)`、没有 `CompositionTarget.Rendering`、没有逐帧逻辑、没有线程。`ChangeStrength` 每次 `new Random()`、`Plugins.FirstOrDefault` 都在 5 秒级，不是热路径。`MTexttimer` 说话被 `TextNum=1000`（约 5000 秒）与状态变化节流。
- Travel：只有 `TravelPet.timer` 1 秒（`TravelPet.cs:189–210`）推进 `Tick`；`Tick` 在暂停时于 `TravelService.cs:920–924` 直接返回。`RetryActivityLogs()` 是空队列即空循环。暂停时 `travelTimer!.Refresh()` 也因 `!travel.IsPaused` 判断跳过。
- 旅行暂停时 DLC 会停掉：场景 100ms timer、悬停 50ms timer、所有 `PNGSpeedAnimation` 的播放循环（Control stop + cancellation）。
- `TravelActivityController.GraphDisplayed` 每次 GraphDisplay 只是 `Interlocked.Exchange` + `BeginInvoke` 一次；sleep 动画 `A_Start → B_Loop` 每次循环会重新 `Display` 一次（GraphDisplayed 一次），但 `CheckActivity` 在暂停原因一致时是 O(1) 比较，不会写档。
- Sleep 的 `MTexttimer` 在状态变化时才会立刻说话；Sleep 动画本身是宿主正常的 PNG 循环（`DisplayBLoopingForce`），不在额外 CPU 之上叠加 Sleep 自己的刷新。

### 3.2 暂停会下降而不是上升

- Travel 暂停路径 `TravelDisplayController.cs:43–48` 确实会 `Player.Stop()`；`TravelScenePlayer.Stop()` 会 `Reset()` + `host.Dispose()`。
- `TravelSceneHost.Dispose()` 会移除 `backViewport`、`frontViewport`、`hover.Viewport` 并退订 `GraphDisplayHandler` 与 `SetPadding(0)`（恢复 petGrid.Margin/窗口位置），不会遗留 50ms/100ms 计时器。
- 所以“Sleep 在旅行中触发”首先表现为**旅行图层消失、渲染负载降低**；如果此时反而 CPU 高，更该查睡眠动画本身/宿主 GC/其他插件，而不是旅行被暂停这一事实。

### 3.3 没找到的自激结构（供复核者证伪）

- Sleep 没有订阅 `GraphDisplayHandler`、`Changed`、`Rendering`；它不会在 Travel 暂停/恢复时被触发。
- Travel 的 `Changed` 是 `Persist()` 发出的，不是每秒发；`RefreshTravel` 的 `host.SetTravelMood` 只在 Travelling 且未暂停时加 Buff、暂停时移除，只在状态变化时发生。
- Travel 没有“发现冲突解除后自动 `Resume()`”的逻辑：全仓搜索 `\.Resume\(` 只有测试/DEBUG 的 `DebugCompleteTravel()` 和 `winGalGame.xaml.cs:2342` 的用户点击。所以“Sleep 睡眠→Travel 暂停→Sleep 醒来→Travel 自动恢复→Sleep 再强制睡觉”的循环**不成立**。
- `TravelService.CheckActivity()` 的“已暂停且原因相同”分支不 `Persist()`；不会每秒重写存档。
- Sleep 的 `AutoSleep` 在把自己的 `nstate` 设为 `Sleep` 之后，Travel 的状态不会修改 Sleep 的 `nstate`；普通路径下不会出现 5 秒一次的 `nstate` 翻转。

### 3.4 一个可能的“睡眠睡不下去”边缘

- `AutoSleep` 的 `sleeperr` 在连续三次发现应该睡但 `Main.State` 不是 Sleep 时，置 `SleepErrState=true`，并说失眠台词，此后不再尝试睡觉，直到每 200 个 `MTexttimer` tick 重置一次。
- 只要 Travel 没有反复把 State 改回 Travel，就不会触发。`TravelSceneHost.Attach` 的覆盖只在开始/继续旅行时调用一次，无法连续三次覆盖。**不认为这是本次 CPU 问题原因。**

---

## 4. 更值得优先验证的 CPU 热点

### 4.1 DLC 旅行动画（已由 DLC 自身报告量化）

`G:\Code\Vpet\VPet.TravelPet\docs\小屋与旅行动画内存优化实测报告.md:34–57`（2026-12-16，Release，DLC 自带 --perf-profile 测试，DLC 单独跑）：

- 30 秒持续播放（res=500）：国道电单车展开 CPU 约 7.1%（Gen2 GC 34），敞篷车 5.7%，海洋游艇展开 4.9%、收起态 3.1%–8.5%。
- 完整出发+回城周期：总 CPU 约 3.0–3.3 秒（res=500 3266 ms；res=1000 2922 ms）。
- 报告同时说明：动画播放走 `PNGSpeedAnimation`（DLC 自己的 `travelpng` 实现），有 15–50ms 的 Delay 帧调度（`PNGSpeedAnimation.cs:751–760`）与多图层随机前景；游艇/出发等大序列可能走 `.trvf` 流式逐帧解压。

**结论**：旅行中比待机高本身就是预期，且与 Sleep 插件无关。如果用户是在“开始旅行后”看到高 CPU，先排查这个。

### 4.2 宿主 Graph 切换触发 `GC.Collect`

- 宿主 `MainDisplay.Display(IGraph graph, ...)` 在切换到不同的 PetGrid 图层时，末尾执行 `Task.Run(GC.Collect)`（`G:\Code\Vpet\Vpet\VpetMain\VPet-Simulator.Core\Display\MainDisplay.cs:621`；`FindDisplayBorder` 的两个分支 `:682`、`:694` 也有）。
- Sleep 的 `DisplaySleep(true)`、`DisplayCEndtoNomal("sleep")`、醒来后宿主执行 `DisplayToNomal` 都会触发若干次 Graph 切换；Travel 的暂停/继续也会触发 `TravelScenePlayer.Stop()`（释放 DLC 动画帧缓存）→ `StartLoop` 重新加载（可能重建图层/GPU 资源）。
- 所以**每次入睡/醒来/手动继续旅行**可能有瞬时 GC + 资源重建峰值。这可以解释“偶尔卡一下/峰值”，不容易解释持续高占用。若 Sleep 的 `sleeperr`/`SleepErrState` 或别的异常导致每 5 秒切换一次，才会持续——需要运行时日志/ETW 才能确认。

### 4.3 宿主新增的每小时 `TravelShowAsync` 任务堆积

来自宿主提交 `205402fd`（2026-12-06 “旅行桌宠DLC预热”）：

- `G:\Code\Vpet\Vpet\VpetMain\VPet-Simulator.Windows\MainWindow.cs:2906–2950`：

```csharp
private async Task TravelShowAsync(int maxDelayMilliseconds)
{
    await Task.Delay(Function.Rnd.Next(10000, maxDelayMilliseconds)).ConfigureAwait(false);
    while (CloseConfirm && !Main.IsIdel)
    {
        await Task.Delay(Function.Rnd.Next(5000, 60000)).ConfigureAwait(false);
    }
    ...
    Main.looptimes = 0;
    Main.Display("wanttravel", AnimatType.A_Start, Main.DisplayBLooping(5, (_) => { ... }));
}
```

- 调用点：`MainWindow.cs:2237` 加载后 `_ = TravelShowAsync(DateTime.Now.Hour > 22 ? 360000 : 3600000)`；`MainWindow.cs:2709` `Event_NewDay += () => _ = TravelShowAsync(86400000)`。**加载一次 + 每小时一次 + 每天一次**。没有取消令牌，也没有“只保留一个待触发提醒”的抑制。
- `Main.IsIdel` 定义在 `MainLogic.cs:503`：`(DisplayType.Type == GraphType.Default || DisplayType.Type == GraphType.Work) && !isPress`。**Sleep 时 DisplayType.Type=Sleep → false；旅行中主显示是 DLC 的 `Common` 图 → false；工作/学习/拖动等也都是 false。**
- 所以如果用户长时间在睡觉或旅行，每小时会多留一个 `Task` 在 `while` 里每 5–60 秒醒来检查一次（平均约 32 秒一次）。它**不是忙等**（不会占满 CPU），但：
  - 任务数与等待时间随连续非 Idel 的时长线性增加；
  - 一旦 `IsIdel` 变回 true，多个等待任务会在几秒到几十秒内先后通过循环，**集中调用 `Main.Display("wanttravel", ...)`**。`Main.Display` 会 stop 前一个同图控制，多个提醒可能互相打断/重复播放 `travelsay` 说话动画（`Main.Say(..., "travelsay", true)`），并触发多次宿主 Graph 切换/GC。
- 这是主机侧**与 Sleep 状态相关的间接放大**（Sleep 延长了 `IsIdel == false` 的时长），但与 Sleep 删除/停用与否无关——只要 DLC 旅行/宿主睡眠动画使 IsIdel=false 就会积累。若用户说“睡一觉后或长途旅行结束后 CPU 突然高/卡顿”，应优先查这个。

### 4.4 其它（未深入，建议列为对照项）

- 宿主 `MainDisplay.DisplaySleep` 的 `DisplayBLoopingForce` 本身让宿主睡眠 PNG 循环；Sleep 只负责进入该状态。
- 宿主 `TravelShowAsync` 在 `.ConfigureAwait(false)` 的线程池续体里调用 `Main.Display`（内部 `Dispatcher.Invoke`），若 UI 线程正忙，线程池线程会阻塞等待；大量堆积时会放大上下文/阻塞而非纯 CPU。
- 未检查其它同时安装的 MOD（如 1350 钓鱼、AutoWork、LLM 相关）对 CPU 的影响；用户安装的 mod 很多，不能排除第三方。

---

## 5. 待验证事项 / 不要直接下结论的点

1. **用户报告的“CPU 占用激增”没有本报告采集到的运行时证据。** 没有 ETW、`dotnet-trace`、PerfView 或任务管理器采样；不能确认是持续 100% 还是瞬时不稳，也不能确认它只在两者同时启用时出现。
2. 没有实际打开 VPet UI 复现（本次只读源码与当前存档）。当前存档（2026-12-21 13:51）显示 `travelpet_save` 的 Trip.State = Idle（最近一次旅行已结束），所以即便那一轮有问题，也无法从存档重建现场。
3. 安装版宿主 DLL（2026-12-21）晚于源码 HEAD（2026-12-07），且安装版 TravelPet DLL 与仓库构建大小不同。**本报告的代码行号只对仓库 HEAD 负责**；若安装版宿主修改过 `TravelShowAsync`/`MainDisplay` 等，需重新反编译对照。
4. Sleep 插件未做运行时验证（例如 `Mode=true` 且旅行开始在不同困意阈值下是否会立刻被拉进睡眠、是否真的会触发 `SleepErrState`）。
5. `Main.Display("wanttravel")` 与 Sleep 的 `looptimes = 0` 重置之间的相互作用（`DisplaySleep`/`DisplayIdel_StateONE` 也会重置 `Main.looptimes`）可能延长 `DisplayBLooping(5, ...)` 的循环次数，但未实测；理论上不会变成紧凑循环（每轮是动画时长级等待）。

---

## 6. 给下一位 AI 的复现 / 采样步骤

### 6.1 先确认安装状态与日志

```powershell
# 安装目录（当前环境）
$vp = 'G:\SteamLibrary\steamapps\common\VPet'
Get-ChildItem "$vp\mod" -Directory | Where-Object { $_.Name -match 'Sleep|TravelPet|AutoWork|VPetLLM' }
Get-Content "$vp\Logs.txt" -Tail 100
# 存档
Get-ChildItem "$vp\Saves" | Sort-Object LastWriteTime -Descending | Select-Object -First 5
```

注意 `Logs.txt` 只有“某人说”/控制台错误，没有时间戳日期，只显示 HH:mm，不能单靠日志判断 CPU。

### 6.2 分组对照（建议顺序）

1. **基线**：禁用 TravelPet 与 Sleep，只留核心，记录空闲 CPU（任务管理器/进程 CPU 时间增量）。
2. **只开 Sleep**：让桌宠进入睡眠（`Mode=true` 可直接改存档 `Sleep:Value` 到 95 或等待），观察入睡/醒来 2–3 个周期。
3. **只开 TravelPet**：出发一个短途（如国道电单车），观察 A/B 段与回城 CPU。
4. **两者都开**：
   - 在 `Value` 接近 90 时开始旅行，看是否立刻入睡并暂停；
   - 睡觉中等待醒来，看是否自动开始工作（ScheduleTask 启用时）；
   - 手动点“继续旅行”，看是否报冲突。
5. **每步记录**：`Main.State` 变化、Sleep 的 `Value/nstate/mstate/SleepErrState`、Travel 的 `Trip.State / PausedUtc / PauseReason`。最方便的临时 instrument 是在 Sleep.MUItimer 开头和 TravelService.CheckActivity 里向文件追加 `HH:mm:ss.fff` 日志（DEBUG 构建；注意两仓库都别改动后忘记还原）。

### 6.3 CPU 采样（Windows）

- 获取 PID 后：
  ```powershell
  # 需要 dotnet-trace（全局工具）
  dotnet-trace collect --process-id <pid> --profile cpu-sampling --duration 00:00:30 --output trace.nettrace
  ```
  用 PerfView / Visual Studio 打开，重点看：
  - `PNGSpeedAnimation.Animation.RunAsync` / `TravelScenePlayer` 的帧调度线程；
  - `System.Windows.Threading.Dispatcher` 上的 `MUItimer`（5s）是否异常频发；
  - `MainWindow.TravelShowAsync` 的异步续体数量；
  - `GC.Collect` / `TravelSceneHost` / `TravelScenePlayer.StartLoop` 调用频度。
- 或 `PerfView /OnlyProviders=* --collect` / `wpr -start CPU` 30 秒后 `wpr -stop trace.etl`。
- 重点区分：CPU 高时 `Main.State` 是 Travel（DLC 动画在跑）还是 Sleep（睡眠动画/GC），`service.Trip.PausedUtc` 是否非空（旅行是否早已暂停）。

### 6.4 如果是 `TravelShowAsync` 堆积

- 在 `MainWindow.TravelShowAsync` 的 `while` 循环前后加计数日志，或在调试器中查看 `Task` 数量。复现方式：让桌宠持续处于 `IsIdel=false`（睡眠、或旅行中打开 DLC），跨过整点后再让状态回到正常，观察是否有多条 `wanttravel` 显示/`Main.Say`。

---

## 7. 建议的修复（按优先级）

### 7.1 Sleep 侧（最小改动即可消除抢状态）

1. `AutoSleep()`（L842–885）在强制写 `State = Sleep` 之前检查 `MW.Main.State`：
   - 如果 `Main.State == Travel`，**不要在 Sleep 里直接写 `State`/`DisplaySleep`**；或者先让旅行 DLC 通过公开接口暂停（例如调用 TravelPet 插件暴露的 `PauseTravelForSleep`），再由 Sleep 进入睡眠；
   - 至少把 Travel 当作类似 Work 的“活动状态”处理，而不是当作 Nomal。
2. `ChangeStrengthTrue()`（L527–575）为 Travel 添加策略：按暂停/清醒计算困意，或明确不推进但也不在旅行开始后立刻入睡（出发时若 Value≥90，可先等待一段宽限期）。
3. `ResumeAutomationAfterSleep()`（L660–683）：只在 `Main.State == Nomal` 时恢复 `ScheduleTask.Start()` / AutoWork；并且**不要恢复由旅行 `PrepareTravel()` 停止的日程**（需要另外区分“Sleep 停的”与“Travel 停的”，当前 `schedulePausedBySleep` 无法区分，因为 Travel 的 Stop 不经过 Sleep）。
4. 建议与 DLC 约定一个共享可见的“旅行是否 active/paused”检查，不要依赖反射。

### 7.2 宿主 / DLC 侧

1. `TravelSceneHost.Attach()`（L65–99）不要无条件写 `main.State = Travel`。至少：
   ```csharp
   if (main.State is Main.WorkingState.Sleep or Main.WorkingState.Work) { /* 拒绝/推迟挂载 */ }
   ```
   或由 `TravelService.Resume/Start` 在无冲突时保证状态；`Attach` 不应成为状态所有权的来源。
2. DLC 的冲突模型可以保留“Sleep 是冲突活动”，但需要一个统一的“开始持续活动”入口（宿主 API）让各插件协商，避免 `Main.State` 被直接写。`TravelService.Pause` 的 `PauseReason` 已经能区分是谁造成的暂停，可以用来恢复后由 DLC 决定是否自动 Resume（当前没有自动 Resume）。
3. 宿主 `TravelShowAsync`（MainWindow.cs:2906）建议：
   - 只保留一个待触发的提醒任务（取消之前的，或用字段/`CancellationTokenSource`）；
   - 等待 `IsIdel` 的循环应有上限或可取消；
   - 在 `catch`/关闭时停止。这样可消除长睡眠/长途旅行后的“瞬间多提醒”放大。
4. 如需要可考虑在宿主 `MainDisplay.Display` 的 `Task.Run(GC.Collect)` 上做节流/合并（高频状态切换时），但这属于宿主全局性能优化，不是本次冲突的必要修复。

---

## 8. 关键证据索引（文件:行）

### Sleep（`G:\Code\Vpet\VPET-Sleep\test\Sleep.cs`）

- L240–247：5 秒 `DispatcherTimer` 创建/启动。
- L295–314：`MUItimer` 每 5 秒做了什么。
- L350–376：`MTexttimer` 说话节流。
- L527–575：`Mode=true` 的 `ChangeStrengthTrue`（Travel 无分支）。
- L620–624：`StrengthFunctionUI` 每 5 秒调 `AutoSleep`。
- L626–683：`SynchronizeAutomationForSleep` / `PauseAutomationForSleep` / `ResumeAutomationAfterSleep`。
- L720–810：`StrengthFunction` 阈值（NSleep/Sleep 判定）。
- L811–840：`AutoSleep` 开头（Mode 超限处理、失眠状态）。
- L842–916：强制入睡与醒来分支。

### 旅行 DLC（`G:\Code\Vpet\VPet.TravelPet\VPet.TravelPet\`）

- `TravelPet.cs:189–210`：1 秒 `DispatcherTimer` 的 Tick 与 Start。
- `TravelPet.cs:886–930`：`UnloadTravelState` 停表/退订/释放。
- `Services\VPetTravelHost.cs:69–76`：`TravelConflict` 映射、`PrepareTravel`。
- `Services\TravelActivityController.cs:14–34`：事件订阅与去重。
- `Services\TravelService.cs:849–897`：`Pause` / `Resume` / `CheckActivity`。
- `Services\TravelService.cs:901–924`：`Tick` 与暂停早退。
- `Services\TravelService.cs:2644–2664`：`Persist` / `WriteSave`。
- `Services\TravelDisplayController.cs:33–85`：`service.Changed` 驱动旅行播放器的开始/停止，含暂停分支。
- `Views\TravelSceneHost.cs:65–99`：Attach 覆盖 State。
- `Views\TravelSceneHost.cs:190–211`：Dispose 清理并可能恢复 State。
- `Views\TravelScenePlayer.cs:59–60`：100ms 场景 timer。
- `Views\TravelScenePlayer.cs:209–228`：`SpawnRandom`。
- `Views\TravelScenePlayer.cs:458–464`：`Stop`。
- `PNGSpeedAnimation.cs:706–776`：帧循环/暂停等待（暂停时 25ms Delay）。
- `PNGSpeedAnimation.cs:779–842`：`Run`（重启同动画时的 Stop 链）。
- `Views\winGalGame.xaml.cs:2342`：唯一正常路径的用户 `Resume()` 入口。
- `docs\小屋与旅行动画内存优化实测报告.md:34–57`：DLC 单独性能数据。

### 宿主（`G:\Code\Vpet\Vpet\VpetMain\`）

- `VPet-Simulator.Core\Display\MainLogic.cs:503`：`IsIdel` 定义。
- `VPet-Simulator.Core\Display\MainLogic.cs:508–571`：`EventTimer_Elapsed` 的 TimeUIHandle 与随机 idle。
- `VPet-Simulator.Core\Display\MainLogic.cs:675`：`State` 字段。
- `VPet-Simulator.Core\Display\MainDisplay.cs:350–362`：`DisplaySleep`。
- `VPet-Simulator.Core\Display\MainDisplay.cs:545–638`：`Display`、`GraphDisplayHandler`、`ShowExistingGraph`。
- `VPet-Simulator.Core\Display\MainDisplay.cs:621,682,694`：切换图层后的 `Task.Run(GC.Collect)`。
- `VPet-Simulator.Windows.Interface\ScheduleTask.cs:236–248,313–327,343–353`：RestTimer/Start/Stop/工作结束回调（System.Timers.Timer）。
- `VPet-Simulator.Core\Display\WorkTimer.xaml.cs:218–247`：`Start` 设 `State=Work`，`Stop` 设回 Nomal。
- `VPet-Simulator.Windows\MainWindow.cs:2237,2709,2906–2950`：`TravelShowAsync` 的调度与循环。
- 提交：`205402fd`（DLC 预热，加入 TravelShowAsync 等）、`3d8e06e9`（循环同动画的 GC/帧缓存修复）、`74f9e672`（说话文本框修复）。
- `VPet-Simulator.Core\Graph\GraphInfo.cs:37–153`：GraphInfo 类型/mode 解析；`GraphInfo.GraphType` 枚举（Default/Sleep/Work/Common…）。

### 编译期/安装版本

- NuGet `VPet-Simulator.Core 1.1.0.66`（DLL 2026-05-19）：`WorkingState` 数值与当前宿主一致（见 §1.3）。
- Sleep DLL：`G:\SteamLibrary\steamapps\common\VPet\mod\9007_Sleep\plugin\Sleep.dll` 35328 bytes，2026-09-13。
- TravelPet DLL：`G:\SteamLibrary\steamapps\common\VPet\mod\1004_DLC_TravelPet\plugin\VPet.TravelPet.dll` 2173152 bytes，2026-12-21 12:20；与仓库构建大小不同。

---

## 9. 复核时的“快速检查清单”

- [ ] `Sleep.cs` 的 `AutoSleep` 是否仍只排除 Work/Sleep（若是，Travel 冲突仍在）。
- [ ] `ResumeAutomationAfterSleep` 是否仍无 `State == Nomal` / 旅行状态守卫。
- [ ] `ChangeStrengthTrue` 是否仍无 Travel 分支。
- [ ] `TravelSceneHost.Attach` 是否仍无条件 `main.State = Travel`。
- [ ] `TravelService.CheckActivity` 是否仍只在冲突时 Pause，没有任何自动 Resume。
- [ ] 运行时 `Main.State`、`Sleep.Value/nstate/SleepErrState`、`Trip.PausedUtc/PauseReason` 的日志或调试器观测是否显示反复切换。
- [ ] 若 CPU 高：此时是否还在播放旅行动画（`TravelScenePlayer` 的 `ActiveAnimations` 非空 / `scene != null`），还是 Sleep 动画 + GC？
- [ ] `TravelShowAsync` 的等待任务数是否随睡眠/旅行时长增长。
- [ ] 安装版宿主源码与仓库 HEAD 是否一致（如果运行时表现与代码不符，先反编译核对安装版）。
