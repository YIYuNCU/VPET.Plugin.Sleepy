using LinePutScript;
using LinePutScript.Localization.WPF;
using Panuon.WPF.UI;
using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using VPet.TravelPet.Interface;
using VPet_Simulator.Core;
using VPet_Simulator.Windows.Interface;

namespace VPET.Evian.Sleep
{
    public class Variable 
    {
        public string Name { get; set; } = string.Empty;
        /// <summary>
        /// 初始体力上限
        /// </summary>
        private double StrengthMax = new double();
        /// <summary>
        /// 当前体力上限
        /// </summary>
        private double StrengthNow = new double();
        /// <summary>
        /// 一桌宠日的时间是3的多少倍
        /// </summary>
        private int multiple = 1;
        /// <summary>
        /// 设置体力上限
        /// </summary>
        public void SetSM(double value)
        {
            StrengthMax = value;
        }
        /// <summary>
        /// 获取体力上限
        /// </summary>
        public double GetSM() 
        {
            return StrengthMax;
        }
        /// <summary>
        /// 设置当前体力上限
        /// </summary>
        public void SetNow(double value)
        {
            StrengthNow = value;
        }
        /// <summary>
        /// 修改当前体力上限
        /// </summary>
        public void ChangeNow(double value)
        {
            StrengthNow += value;
        }
        /// <summary>
        /// 获取当前体力上限
        /// </summary>
        public double GetNow()
        {
            return StrengthNow;
        }
        /// <summary>
        /// 设置倍数
        /// </summary>
        public void SetMul(int value)
        {
            multiple = value;
        }
        /// <summary>
        /// 获取倍数
        /// </summary>
        public int GetMul()
        {
            return multiple;
        }
    }
    enum State
    {
        NSleepy = 0,
        LSleepy = 1,
        MSleepy = 2,
        HSleepy = 3,
        NSleep = 4,
        Sleep = 5,
        Sleepless = 6
    };
    public class Sleep : MainPlugin
    {
        public Variable variable = new Variable();
        TextBlock SleepyTextBlock;
        public TextBlock SleepyChange;
        ProgressBar SleepyProgressBarMax;
        public double timepass = new double();
        private string percent = new string("");
        private Main mmain;
        private double worlvalue = 0.0;
        private double LastValue = 0.0;
        public override string PluginName => "Sleep";
        /// <summary>
        /// 无困意值对话
        /// </summary>
        private List<ClickText> mnostext = new List<ClickText>();
        /// <summary>
        /// 低困意值对话
        /// </summary>
        private List<ClickText> mlstext = new List<ClickText>();
        /// <summary>
        /// 中困意值对话
        /// </summary>
        private List<ClickText> mmstext = new List<ClickText>();
        /// <summary>
        /// 高困意值对话
        /// </summary>
        private List<ClickText> mhstext = new List<ClickText>();
        /// <summary>
        /// 需要睡觉对话
        /// </summary>
        private List<ClickText> mnestext = new List<ClickText>();
        /// <summary>
        /// 梦话
        /// </summary>
        private List<ClickText> msltext = new List<ClickText>();
        /// <summary>
        /// 失眠抱怨
        /// </summary>
        private List<ClickText> msleepless = new List<ClickText>();
        /// <summary>
        /// 睡眠过多抱怨
        /// </summary>
        private List<ClickText> moversleep = new List<ClickText>();
        private long TextNum = 300;
        private long ERRNUM = 200;
        private bool SleepErrState = false;
        private State nstate = State.NSleepy;
        private long sleeperr = -1;
        private long nsleeperr = -1;
        public bool Mode = false;
        State mstate = State.Sleep;
        public double AwakeHour = 2.8;
        public double SleepHour = 0.2;
        public bool Enable = true;
        private double Value = 5; 
        public DispatcherTimer mUItimer;
        private double FoodChange = 0;
        private bool FoodErr = false;
        private bool FoodErrMax = false;
        public bool LLMCheck { get; private set; }
        public bool LLMEnable = false;
        private readonly SemaphoreSlim llmRequestGate = new(1, 1);
        private DateTime lastUpdateUtc;
        private DateTime lastLLMRequestUtc = DateTime.MinValue;
        private bool schedulePausedBySleep;
        private bool autoWorkPausedBySleep;
        private MainPlugin? pausedAutoWorkPlugin;
        private readonly TravelPetIntegration travelIntegration;
        private const double MaxElapsedSeconds = 15;
        private int phoneRefreshQueued;
        /// <summary>
        /// 文本文档
        /// </summary>
        public LpsDocument MTexts;
#pragma warning disable CS8618 // 在退出构造函数时，不可为 null 的字段必须包含非 null 值。请考虑声明为可以为 null。
        public Sleep(IMainWindow mainwin) : base(mainwin)
#pragma warning restore CS8618 // 在退出构造函数时，不可为 null 的字段必须包含非 null 值。请考虑声明为可以为 null。
        {
            travelIntegration = new TravelPetIntegration(
                () => MW.DynamicResources.TryGetValue(ITravelPetApi.DynamicResourceKey, out var resource)
                    ? resource as ITravelPetApi
                    : null,
                () => MW.GameSavesData);
            travelIntegration.Changed += OnTravelStateChanged;
        }

        private void OnTravelStateChanged()
        {
            try
            {
                var dispatcher = MW?.Dispatcher;
                if (dispatcher is null || dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
                    return;
                if (dispatcher.CheckAccess())
                {
                    RefreshTravelPhoneApp();
                    return;
                }
                if (Interlocked.Exchange(ref phoneRefreshQueued, 1) == 1)
                    return;
                dispatcher.BeginInvoke(new Action(() =>
                {
                    Interlocked.Exchange(ref phoneRefreshQueued, 0);
                    RefreshTravelPhoneApp();
                }));
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.WriteLine($"Sleep: 处理旅行状态变化失败：{ex.Message}");
            }
        }
        /// <summary>
        /// 当桌宠开启，加载mod的时候会调用这个函数
        /// </summary>
        public override void LoadPlugin()
        {
            variable.SetSM(MW.GameSavesData.GameSave.StrengthMax);

            if (!string.IsNullOrEmpty(MW.GameSavesData["Sleep"].GetString("Value")))
                Value = MW.GameSavesData["Sleep"][(gdbe)"Value"];
            else
                MW.GameSavesData["Sleep"][(gdbe)"Value"] = Value;
            if (!string.IsNullOrEmpty(MW.GameSavesData["Sleep"].GetString("Enable")))
                Enable = MW.GameSavesData["Sleep"][(gbol)"Enable"];
            else
                Enable = true;
            if (!string.IsNullOrEmpty(MW.GameSavesData["Sleep"].GetString("Multiple")))
            {
                variable.SetMul(MW.GameSavesData["Sleep"][(gint)"Multiple"]);
            }
            else
            {
                MW.GameSavesData["Sleep"][(gint)"Multiple"] = variable.GetMul();
            }
            if (!string.IsNullOrEmpty(MW.GameSavesData["Sleep"].GetString("Mode")))
            {
                Mode = MW.GameSavesData["Sleep"][(gbol)"Mode"];
            }
            else
            {
                MW.GameSavesData["Sleep"][(gbol)"Mode"] = false;
            }
            if (!string.IsNullOrEmpty(MW.GameSavesData["Sleep"].GetString("AwakeHour")))
            {
                AwakeHour = MW.GameSavesData["Sleep"][(gdbe)"AwakeHour"];
            }
            else
            {
                MW.GameSavesData["Sleep"][(gdbe)"AwakeHour"] = AwakeHour;
            }
            if (!string.IsNullOrEmpty(MW.GameSavesData["Sleep"].GetString("SleepHour")))
            {
                SleepHour = MW.GameSavesData["Sleep"][(gdbe)"SleepHour"];
            }
            else
            {
                MW.GameSavesData["Sleep"][(gdbe)"SleepHour"] = SleepHour;
            }
            if (!string.IsNullOrEmpty(MW.GameSavesData["Sleep"].GetString("LLMEnable")))
                LLMEnable = MW.GameSavesData["Sleep"][(gbol)"LLMEnable"];
            ///添加列表项
            MenuItem modset = MW.Main.ToolBar.MenuMODConfig;
            modset.Visibility = Visibility.Visible;
            var menuItem = new MenuItem()
            {
                Header = "Sleep".Translate(),
                HorizontalContentAlignment = HorizontalAlignment.Center,
            };
            menuItem.Click += (s, e) => { Setting(); };
            modset.Items.Add(menuItem);
            //////读取文本文件
            mlstext = MW.ClickTexts.FindAll(x => x.Working == "LowSleepyText");
            mmstext = MW.ClickTexts.FindAll(x => x.Working == "MidSleepyText");
            mhstext = MW.ClickTexts.FindAll(x => x.Working == "HighSleepyText");
            msltext = MW.ClickTexts.FindAll(x => x.Working == "SleepText");
            mnostext = MW.ClickTexts.FindAll(x => x.Working == "NoSleepyText");
            mnestext = MW.ClickTexts.FindAll(x => x.Working == "NeedSleepText");
            msleepless = MW.ClickTexts.FindAll(x => x.Working == "SleeplessText");
            moversleep = MW.ClickTexts.FindAll(x => x.Working == "OverSleepText");
            Grid grid = MW.Main.ToolBar.gdPanel;
            timepass = (0.0417-MW.GameSavesData.GameSave.Level / (1100* 100)) * (MW.GameSavesData.GameSave.StrengthMax / 100)/ variable.GetMul() ;
            worlvalue = 0.256 * 0.0417 * 0.03;
            AddRow(grid);
            mUItimer = new DispatcherTimer();
            mUItimer.Interval = new TimeSpan(0, 0, 0, 5);
            mUItimer.Tick += new EventHandler(MUItimer);
            mUItimer.Tick += new EventHandler(MTexttimer);
            if(Enable)
            {
                mUItimer.Start();
            }
            if (double.IsNaN(Value) || double.IsInfinity(Value))
            {
                Value = 5;
            }
            else if (Value < 0)
            {
                Value = 5;
            }
            else if (Value > 100)
            {
                Value = 100;
            }
            variable.SetNow((1 - Value / 100) * variable.GetSM());
            LastValue = Value;
            lastUpdateUtc = DateTime.UtcNow;
            mmain = MW.Main;
            MW.Event_TakeItem += MTakeItemEvent;
            RefreshTravelPhoneApp();
            ///base.LoadPlugin();
        }

        public override void GameLoaded()
        {
            lastUpdateUtc = DateTime.UtcNow;
            RefreshLLMAvailability();
            RefreshTravelPhoneApp();
        }

        public override void Save()
        {
            if (MW?.GameSavesData is null)
                return;
            variable.SetSM(MW.GameSavesData.GameSave.StrengthMax);
            variable.SetNow((1 - Value / 100) * variable.GetSM());
            MW.GameSavesData["Sleep"][(gdbe)"Value"] = Value;
            MW.GameSavesData["Sleep"][(gdbe)"StrengthNow"] = variable.GetNow();
        }

        internal void ResetTimerClock()
        {
            lastUpdateUtc = DateTime.UtcNow;
        }

        public void RefreshLLMAvailability()
        {
            var plugin = GetVPetLLMPlugin();
            var apiName = MW.TalkBoxCurr?.APIName ?? "<none>";
            LLMCheck = plugin is not null
                && string.Equals(apiName, "VPetLLM", StringComparison.OrdinalIgnoreCase);
            if (!LLMCheck)
                LLMEnable = false;
        }

        private MainPlugin? GetVPetLLMPlugin()
        {
            return MW.Plugins.FirstOrDefault(x => x.PluginName.Equals("VPetLLM", StringComparison.OrdinalIgnoreCase));
        }
        public void MTakeItemEvent(Food food)
        {
            if (food == null)
            {
                return;
            }
            if (food.Type == Food.FoodType.Functional)
            {
                var Strength = food.Strength;
                while (Strength > 8.5)
                {
                    Strength /= 10;
                }
                FoodChange += Strength;
            }
        }
        private void MUItimer(object? sender, EventArgs e)
        {
            var now = DateTime.UtcNow;
            var elapsedSeconds = (now - lastUpdateUtc).TotalSeconds;
            lastUpdateUtc = now;
            if (elapsedSeconds <= 0 || elapsedSeconds > MaxElapsedSeconds)
                elapsedSeconds = 5;
            if(Mode)
            {
                ChangeStrengthTrue(mmain, elapsedSeconds);
            }
            else
            {
                ChangeStrength(mmain, elapsedSeconds);
            }
            SleepyChangeUI(mmain);
            StrengthFunctionUI(mmain);
            SynchronizeAutomationForSleep();
            Punish();
            RefreshTravelPhoneApp();
            winBand?.RefreshSleepStatus();
        }
        private void Punish()
        {
            if (FoodChange < 0) 
            {
                FoodChange = 0;
            }
            if(FoodChange > 50)
            {
                FoodChange -= 1;
                MW.GameSavesData.GameSave.Health -= 0.1;
                if(!FoodErr)
                {
                    FoodErr = true;
                    MW.Main.SayRnd("感觉有点不舒服，是不是摄入太多功能性产品了".Translate());
                }
            }
            if(FoodChange > 100)
            {
                MW.GameSavesData.GameSave.Health -= 2;
                MW.GameSavesData.GameSave.StrengthFood -= 0.06 * MW.GameSavesData.GameSave.StrengthMax;
                MW.GameSavesData.GameSave.StrengthDrink -= 0.06 * MW.GameSavesData.GameSave.StrengthMax;
                FoodChange -= 20;
                MW.GameSavesData.GameSave.Mode = IGameSave.ModeType.PoorCondition;
                if (!FoodErrMax)
                {
                    FoodErrMax = true;
                    MW.Main.Say("呕...感觉好难受...下次再也不吃这么多功能性产品了".Translate(), "squat");
                }
            }
            if(FoodChange < 10)
            {
                FoodErr = false;
                FoodErrMax = false;
            }
        }
        private void MTexttimer(object? sender, EventArgs e)
        {
            if (--ERRNUM <= 0) 
            {
                sleeperr = -1;
                nsleeperr = -1;
                SleepErrState = false;
                ERRNUM = 200;
            }
            if(SleepErrState == true)
            {
                return;
            }
            if(--TextNum <= 0 || mstate != nstate)
            {
                TextNum = 1000;
                mstate = nstate;
                /**********说话部分代码实现**************/
                Random random = new Random(DateTime.Now.Nanosecond);
                var rand = random.Next();

                var fallback = GetStateText(mstate, rand);
                if (!string.IsNullOrWhiteSpace(fallback))
                    _ = SpeakStateAsync(mstate, fallback);
                /**********说话部分代码实现**************/
            }
        }

        private string GetStateText(State state, int random)
        {
            var texts = state switch
            {
                State.NSleepy => mnostext,
                State.LSleepy => mlstext,
                State.MSleepy => mmstext,
                State.HSleepy => mhstext,
                State.NSleep => mnestext,
                State.Sleep => msltext,
                _ => new List<ClickText>()
            };
            return texts.Count == 0 ? string.Empty : texts[random % texts.Count].TranslateText;
        }

        private async Task SpeakStateAsync(State state, string fallback)
        {
            if (!LLMCheck || !LLMEnable)
            {
                MW.Main.Say(fallback);
                return;
            }

            if (!await llmRequestGate.WaitAsync(0).ConfigureAwait(false))
            {
                MW.Main.Say(fallback);
                return;
            }
            try
            {
                RefreshLLMAvailability();
                if (!LLMCheck)
                {
                    MW.Main.Say(fallback);
                    return;
                }

                var response = await RequestVPetLLMResponseAsync(state).ConfigureAwait(false);
            }
            catch
            {
                _ = Application.Current.Dispatcher.BeginInvoke(new Action(() => MW.Main.Say(fallback)));
            }
            finally
            {
                llmRequestGate.Release();
            }
        }

        // Keep all VPetLLM type references out of SpeakStateAsync so it can run without VPetLLM.dll.
        private async Task<string?> RequestVPetLLMResponseAsync(State state)
        {
            var plugin = GetVPetLLMPlugin();
            if (plugin is not global::VPetLLM.VPetLLM llmPlugin || llmPlugin.ChatCore is null)
                return null;
            if (DateTime.UtcNow - lastLLMRequestUtc < TimeSpan.FromMinutes(15))
                return null;

            var prompt = $"请根据桌宠当前状态生成一句简短、自然、可爱的中文自动对话。困意值为 {Value:F1}/100，困意状态为 {state}，桌宠当前处于 {MW.Main.State}。只输出要对主人说的话，不要解释，不要使用引号。";
            lastLLMRequestUtc = DateTime.UtcNow;
            return await llmPlugin.SendChat(prompt).ConfigureAwait(false);
        }
        public winSetting? winSetting;
        public winSleepBand? winBand;
        public override void Setting()
        {
            if (winSetting == null)
            {
                winSetting = new winSetting(this);
                winSetting.Show();
            }
            else
            {
                if (winSetting.WindowState == WindowState.Minimized)
                    winSetting.WindowState = WindowState.Normal;
                winSetting.Activate();
                winSetting.Topmost = true;
                winSetting.Topmost = false;
            }
        }

        internal void OpenSleepBandPage()
        {
            if (winBand == null)
            {
                winBand = new winSleepBand(this);
                winBand.Show();
                return;
            }
            winBand.RefreshSleepStatus();
            if (winBand.WindowState == WindowState.Minimized)
                winBand.WindowState = WindowState.Normal;
            winBand.Activate();
            winBand.Topmost = true;
            winBand.Topmost = false;
        }
        /// <summary>
        /// 改变UI进度条
        /// </summary>
        private void SleepyChangeUI(Main main)
        {
            var TimePass = LastValue - Value;
            LastValue = Value;
            TimePass = -100 * TimePass;
            if (Math.Abs(TimePass) > 0.1)
                SleepyChange.Text = $"{TimePass:f2}/ht";
            else if (Math.Abs(TimePass) > 0.01)
                SleepyChange.Text = $"{TimePass:f3}/ht";
            else 
                SleepyChange.Text = $"{TimePass:f4}/ht";
            var value = Value;
            SleepyProgressBarMax.Value = value;
        }
        /// <summary>
        /// 添加状态条
        /// </summary>
        /// <param name="grid">添加位置</param>
        private void AddRow(Grid grid)
        {
            SleepyTextBlock = new TextBlock();
            SleepyChange = new TextBlock();
            SleepyProgressBarMax = new ProgressBar();
            grid.RowDefinitions.Add(new RowDefinition());
            int newRowIndex = grid.RowDefinitions.Count - 1;
            ///说明文本
            SleepyTextBlock.Text = "困意值".Translate();
            grid.Children.Add(SleepyTextBlock);
            Grid.SetRow(SleepyTextBlock, newRowIndex);
            Grid.SetColumn(SleepyTextBlock, 0);
            ///最大值的条
            SleepyProgressBarMax.Height = 20;
            SleepyProgressBarMax.VerticalAlignment = VerticalAlignment.Center;
            ProgressBarHelper.SetCornerRadius(SleepyProgressBarMax, new CornerRadius(10));
            SleepyProgressBarMax.Background = null;
            SleepyProgressBarMax.FontSize = 20;
            SleepyProgressBarMax.Foreground = GetForeground(1 - (variable.GetNow() / variable.GetSM()));
            SleepyProgressBarMax.Maximum = 100;
            SleepyProgressBarMax.Opacity = 1;
            var value = Value;
            SleepyProgressBarMax.Value = value;
            SleepyProgressBarMax.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#EEEEEE"));
            SleepyProgressBarMax.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#BCBCBC"));
            ProgressBarHelper.AddGeneratingPercentTextHandler(SleepyProgressBarMax, PgbSleepy_GeneratingPercentText);
            ProgressBarHelper.SetIsPercentVisible(SleepyProgressBarMax,true);
            grid.Children.Add(SleepyProgressBarMax);
            Grid.SetRow(SleepyProgressBarMax, newRowIndex);
            Grid.SetColumn(SleepyProgressBarMax, 2);
            ///改变文本
            SleepyChange.Text = $"0.00/t";
            SleepyChange.HorizontalAlignment = HorizontalAlignment.Right;
            SleepyChange.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#039BE5"));
            grid.Children.Add(SleepyChange);
            Grid.SetRow(SleepyChange, newRowIndex);
            Grid.SetColumn(SleepyChange, 4);
        }
        /// <summary>
        /// 改变显示的变化值
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void PgbSleepy_GeneratingPercentText(object sender, GeneratingPercentTextRoutedEventArgs e)
        {
            var progressBar = (ProgressBar)sender;
            progressBar.Foreground = GetForeground(Value / 100);
            var value = Value;
            e.Text = $"{value:f2} / {100:f0}";
        }
        /// <summary>
        /// 改变困意值
        /// </summary>
        private void ChangeStrengthTrue(Main main, double elapsedSeconds)
        {
            if (!MW.Core.Controller.EnableFunction)
            {
                return;
            }
            var elapsedHours = elapsedSeconds / 3600.0;
            var delnum = 0.0;
            var awakeHour = Math.Max(0.01, AwakeHour);
            var sleepHour = Math.Max(0.01, SleepHour);
            var effectiveSleepHour = Math.Max(0.01, sleepHour * travelIntegration.SleepHourFactor);
            if (MW.Main.State == Main.WorkingState.Nomal || MW.Main.State == Main.WorkingState.Travel)
            {
                delnum = 100 * elapsedHours / awakeHour;
            }
            else if (MW.Main.State == Main.WorkingState.Sleep)
            {
                delnum = -100 * elapsedHours / effectiveSleepHour;
            }
            else if (MW.Main.State == Main.WorkingState.Work && MW.Main.NowWork.Type != GraphHelper.Work.WorkType.Play)
            {
                var SCWork = 1.0 * (Math.Abs(MW.Main.NowWork.Feeling) + MW.Main.NowWork.StrengthDrink + MW.Main.NowWork.StrengthFood) / 3;
                SCWork *= 100 * elapsedHours / awakeHour / 600;
                delnum = SCWork + 100 * elapsedHours / awakeHour;
            }
            else if (MW.Main.State == Main.WorkingState.Work && MW.Main.NowWork.Type == GraphHelper.Work.WorkType.Play)
            {
                var SCWork = 1.0 * (-Math.Abs(MW.Main.NowWork.Feeling) + MW.Main.NowWork.StrengthDrink + MW.Main.NowWork.StrengthFood) / 3;
                SCWork *= 100 * elapsedHours / awakeHour / 600;
                delnum = SCWork + 100 * elapsedHours / awakeHour;
            }
            if (MW.Main.State == Main.WorkingState.Sleep)
            {
                delnum += FoodChange * elapsedHours / 160 / effectiveSleepHour;
                FoodChange -= FoodChange * elapsedHours / 480 / effectiveSleepHour;
            }
            else
            {
                delnum -= FoodChange * elapsedHours / 32 / awakeHour;
                FoodChange -= FoodChange * elapsedHours / 96 / awakeHour;
            }
            FoodChange = Math.Max(0, FoodChange);
            Value += delnum;
            if(Value < 0)
            {
                Value = 0;
            }    
            else if(Value > 100)
            {
                Value = 100;
            }
            variable.SetSM(MW.GameSavesData.GameSave.StrengthMax);
            variable.SetNow((1 - Value / 100) * variable.GetSM());
            MW.GameSavesData["Sleep"][(gdbe)"Value"] = Value;
        }
        private void ChangeStrength(Main main, double elapsedSeconds)
        {
            if (!MW.Core.Controller.EnableFunction)
            {
                return;
            }
            var save = MW.GameSavesData.GameSave;
            var strengthMax = Math.Max(1, save.StrengthMax);
            variable.SetSM(strengthMax);
            // 经典模式的困意值直接以百分比为准，不再和可能被 Buff 改变的 StrengthMax 绑定，
            // 避免读档后 StrengthMax 变化导致困意值凭空放大。
            var tickScale = Math.Clamp(elapsedSeconds / 5.0, 0.0, MaxElapsedSeconds / 5.0);
            var multiple = Math.Max(1, variable.GetMul());
            var baseFactor = Math.Max(0.0001, 0.0417 - save.Level / 110000.0) / multiple;
            Random random = new Random(DateTime.Now.Millisecond);
            var ransub = 1.0 * ((double)random.Next() % 5 - 2.5) / 100;
            var delta = 0.0;
            if (MW.Main.State == Main.WorkingState.Nomal || MW.Main.State == Main.WorkingState.Travel)
            {
                delta += baseFactor * (1 + ransub);
            }
            else if (MW.Main.State == Main.WorkingState.Sleep)
            {
                delta -= 5 * baseFactor * (1 + ransub);
            }
            else if (MW.Main.State == Main.WorkingState.Work && MW.Main.NowWork.Type != GraphHelper.Work.WorkType.Play)
            {
                var SCWork = 1.0 * (Math.Abs(MW.Main.NowWork.Feeling) + MW.Main.NowWork.StrengthDrink + MW.Main.NowWork.StrengthFood) / 3;
                delta += baseFactor * (1 + ransub) + SCWork * worlvalue * 100 / strengthMax;
            }
            else if (MW.Main.State == Main.WorkingState.Work && MW.Main.NowWork.Type == GraphHelper.Work.WorkType.Play)
            {
                var SCWork = 1.0 * (-Math.Abs(MW.Main.NowWork.Feeling) + MW.Main.NowWork.StrengthDrink + MW.Main.NowWork.StrengthFood) / 3;
                delta += baseFactor * (1 + ransub) + SCWork * worlvalue * 100 / strengthMax;
            }
            if (MW.Main.State == Main.WorkingState.Sleep)
            {
                delta += FoodChange / 16 / 5 / multiple / strengthMax * 100;
                FoodChange -= FoodChange / 80 / 5 / multiple * tickScale;
            }
            else
            {
                delta -= FoodChange / 16 / multiple / strengthMax * 100;
                FoodChange -= FoodChange / 80 / multiple * tickScale;
            }
            FoodChange = Math.Max(0, FoodChange);
            Value = Math.Clamp(Value + delta * tickScale, 0, 100);
            timepass = baseFactor * strengthMax / 100;
            variable.SetNow((1 - Value / 100) * strengthMax);
            MW.GameSavesData["Sleep"][(gdbe)"Value"] = Value;
        }
        /// <summary>
        /// 困意值功能UI
        /// </summary>
        /// <param name="main"></param>
        private void StrengthFunctionUI(Main main)
        {
            StrengthFunction(0.05);
            AutoSleep();
        }

        private void SynchronizeAutomationForSleep()
        {
            if (MW.Main.State == Main.WorkingState.Sleep)
            {
                PauseAutomationForSleep();
                return;
            }

            ResumeAutomationAfterSleep();
        }

        private void PauseAutomationForSleep()
        {
            if (!schedulePausedBySleep && MW.ScheduleTask.IsOn)
            {
                MW.ScheduleTask.Stop();
                schedulePausedBySleep = true;
            }

            if (autoWorkPausedBySleep)
                return;

            var autoWorkPlugin = MW.Plugins.FirstOrDefault(x => x.PluginName.Equals("AutoWork", StringComparison.OrdinalIgnoreCase));
            var setting = autoWorkPlugin?.GetType().GetField("Set")?.GetValue(autoWorkPlugin)
                ?? autoWorkPlugin?.GetType().GetProperty("Set")?.GetValue(autoWorkPlugin);
            var enable = setting?.GetType().GetProperty("Enable");
            if (enable?.GetValue(setting) is true)
            {
                enable.SetValue(setting, false);
                autoWorkPausedBySleep = true;
                pausedAutoWorkPlugin = autoWorkPlugin;
            }
        }

        private void ResumeAutomationAfterSleep()
        {
            if (travelIntegration.IsTravelRunning)
                return;

            if (schedulePausedBySleep)
            {
                MW.ScheduleTask.Start();
                schedulePausedBySleep = false;
            }

            if (!autoWorkPausedBySleep || pausedAutoWorkPlugin is null)
                return;

            var pluginType = pausedAutoWorkPlugin.GetType();
            var setting = pluginType.GetField("Set")?.GetValue(pausedAutoWorkPlugin)
                ?? pluginType.GetProperty("Set")?.GetValue(pausedAutoWorkPlugin);
            var enable = setting?.GetType().GetProperty("Enable");
            if (enable is not null)
            {
                enable.SetValue(setting, true);
                pluginType.GetMethod("autowork_origin", Type.EmptyTypes)?.Invoke(pausedAutoWorkPlugin, null);
            }

            autoWorkPausedBySleep = false;
            pausedAutoWorkPlugin = null;
        }
        /// <summary>
        /// 改变困意值
        /// </summary>
        /// <param name="TimePass">改变的值</param>
        private void StrengthChange(double TimePass)
        {
            variable.SetSM(MW.GameSavesData.GameSave.StrengthMax);
            if ((variable.GetNow() + TimePass) <= variable.GetSM() && (variable.GetNow() + TimePass) >= 0) 
            {
                variable.ChangeNow(TimePass);
            }
            
        }
        /// <summary>
        /// 获取刷子
        /// </summary>
        /// <param name="value"></param>
        /// <returns></returns>
        private Brush GetForeground(double value)
        {
            if (value <= 0.5)
            { 
                return MW.Main.FindResource("SuccessProgressBarForeground") as Brush;
            }

            if (value <= 0.85)
            {
                return MW.Main.FindResource("WarningProgressBarForeground") as Brush;
            }

            return MW.Main.FindResource("DangerProgressBarForeground") as Brush;
        }
        /// <summary>
        /// 困意值奖惩数值
        /// </summary>
        /// <param name="TimePass"></param>
        private void StrengthFunction(double TimePass)
        {
            double freedrop = (DateTime.Now - MW.Main.LastInteractionTime).TotalMinutes;
            if (freedrop < 1)
                freedrop = 0;
            else
                freedrop = Math.Min(Math.Sqrt(freedrop) * TimePass / 4, MW.GameSavesData.GameSave.FeelingMax / 800);
            if (MW.Main.State != Main.WorkingState.Sleep)
            {
                if (Value <= 30)
                {
                    nstate = State.NSleepy;
                    if ((MW.GameSavesData.GameSave.Feeling + 2 * freedrop) < 100)
                    {
                        MW.GameSavesData.GameSave.FeelingChange(2 * freedrop);
                    }
                    if (MW.GameSavesData.GameSave.Health <= 2 * TimePass + MW.GameSavesData.GameSave.Health)
                    {
                        MW.GameSavesData.GameSave.Health += Function.Rnd.Next(0, 2) * TimePass;
                    }
                    if (MW.GameSavesData.GameSave.Health > 100)
                    {
                        MW.GameSavesData.GameSave.Health = 100;
                    }
                }
                else if (Value <= 50)
                {
                    nstate = State.LSleepy;
                }
                else if (Value <= 60)
                {
                    nstate = State.MSleepy;
                }
                else if (Value <= 70)
                {
                    nstate = State.HSleepy;
                }
                else if (Value <= 90)
                {
                    nstate = State.NSleep;
                    var feelingdouble = 0.0;
                    if (Value <= 85)
                    {
                        feelingdouble = Function.Rnd.Next(0, 3) / 10.0;
                        if ((MW.GameSavesData.GameSave.Feeling - feelingdouble * freedrop) > 0)
                        {
                            MW.GameSavesData.GameSave.FeelingChange(-(feelingdouble * freedrop));
                        }
                    }
                    else
                    {
                        feelingdouble = Function.Rnd.Next(5, 15) / 10.0;
                        if ((MW.GameSavesData.GameSave.Feeling - feelingdouble * freedrop) > 0)
                        {
                            MW.GameSavesData.GameSave.FeelingChange(-(feelingdouble * freedrop));
                        }
                        if (MW.GameSavesData.GameSave.Health - 2 * TimePass > 0)
                        {
                            MW.GameSavesData.GameSave.Health -= Function.Rnd.Next(0, 2) * TimePass;
                        }
                    }
                }
                else
                {
                    nstate = State.Sleep;
                }
            }
            else
            {
                if (Value <= 5)
                {
                    nstate = State.NSleepy;
                }
                else if (Value <= 30)
                {
                    nstate = State.Sleep;
                    if ((MW.GameSavesData.GameSave.Feeling + 2 * freedrop) < 100)
                    {
                        MW.GameSavesData.GameSave.FeelingChange(2 * freedrop);
                    }
                    if (MW.GameSavesData.GameSave.Health <= 2 * TimePass + MW.GameSavesData.GameSave.Health)
                    {
                        MW.GameSavesData.GameSave.Health += Function.Rnd.Next(0, 2) * TimePass;
                    }
                }
                else if (Value <= 50)
                {
                    nstate = State.Sleep;
                }
            }
        }
        private void AutoSleep()
        {
            if (Value < 0 && Mode == true)
            {
                variable.SetNow(0.05 * variable.GetSM());
            }
            else if (Value > 100 && Mode == true) 
            {
                variable.SetNow(0.80 * variable.GetSM());
            }
            else if(Value < 0)
            {
                Value = 5;
            }
            else if(Value >100)
            {
                Value = 80;
            }
            if(SleepErrState == true && MW.Main.State == Main.WorkingState.Sleep) 
            {
                Random random = new Random(DateTime.Now.Nanosecond);
                var rand = random.Next();
                MW.Main.Say(msleepless[rand % msleepless.Count].Text);
                MW.Main.State = Main.WorkingState.Nomal;
                MW.Main.DisplayCEndtoNomal("sleep");
                travelIntegration.ResumeAfterSleep();
                return;
            }
            else if(SleepErrState == true)
            {
                return;
            }
            if(nstate == State.NSleep)
            {
                if(MW.Main.State != Main.WorkingState.Work && MW.Main.State != Main.WorkingState.Sleep) 
                {
                    if (!travelIntegration.TryPrepareSleep())
                        return;
                    sleeperr += 1;
                    if (sleeperr >= 3)
                    {
                        if(SleepErrState == false)
                        {
                            Random random = new Random(DateTime.Now.Nanosecond);
                            var rand = random.Next();
                            MW.Main.Say(msleepless[rand % msleepless.Count].Text);
                            SleepErrState = true;
                        }
                        return;
                    }
                    MW.Main.State = Main.WorkingState.Sleep;
                    MW.Main.DisplaySleep(true);
                    nstate = State.Sleep;
                }
            }
            else if(nstate == State.Sleep) 
            {
                if(MW.Main.State != Main.WorkingState.Sleep) 
                {
                    if (!travelIntegration.TryPrepareSleep())
                        return;
                    sleeperr += 1;
                    if (MW.Main.State == Main.WorkingState.Work)
                    {
                        MW.Main.WorkTimer.Stop();
                    }
                    if (sleeperr >= 3)
                    {
                        if (SleepErrState == false)
                        {
                            Random random = new Random(DateTime.Now.Nanosecond);
                            var rand = random.Next();
                            MW.Main.Say(msleepless[rand % msleepless.Count].Text);
                            SleepErrState = true;
                        }
                        return;
                    }
                    MW.Main.State = Main.WorkingState.Sleep;
                    MW.Main.DisplaySleep(true);
                }
            }
            if(mstate == State.NSleepy)
            {
                if (MW.Main.State == Main.WorkingState.Sleep)
                {
                    nsleeperr += 1;
                    Random random = new Random(DateTime.Now.Nanosecond);
                    var rand = random.Next();
                    MW.Main.State = Main.WorkingState.Nomal;
                    MW.Main.DisplayCEndtoNomal("sleep");
                    travelIntegration.ResumeAfterSleep();
                    nstate = State.NSleepy;
                    if (moversleep.Count <= 0) return;
                    if(nsleeperr > 0) MW.Main.Say(moversleep[rand % moversleep.Count].Text);
                }
            }
            else if(mstate == State.LSleepy) 
            {
                if (MW.Main.State == Main.WorkingState.Sleep)
                {
                    Random random = new Random(DateTime.Now.Nanosecond);
                    var rand = random.Next(1000);
                    if (rand >= 900)
                    {
                        nsleeperr += 1;
                        if (nsleeperr > 0) MW.Main.Say(moversleep[rand % moversleep.Count].Text);
                        MW.Main.State = Main.WorkingState.Nomal;
                        MW.Main.DisplayCEndtoNomal("sleep");
                        travelIntegration.ResumeAfterSleep();
                        nstate = State.LSleepy;
                    }
                }
            }
        }

        public override void EndGame()
        {
            mUItimer?.Stop();
            travelIntegration.Reset();
        }

        internal void RefreshTravelPhoneApp()
        {
            try
            {
                var description = GetTravelPhoneDescription();
                var badgeText = GetTravelPhoneBadge();
                travelIntegration.RefreshPhoneApp(description, badgeText, Enable, OpenSleepBandPage);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.WriteLine($"Sleep: 刷新旅行手机失败：{ex.Message}");
            }
        }

        internal string GetTravelPhoneDescription()
            => BuildTravelPhoneDescription(travelIntegration.GetStatusSnapshot());

        internal double CurrentSleepiness => Value;

        private string BuildTravelPhoneDescription(TravelStatusSnapshot? status)
        {
            if (!Enable)
                return "睡眠已关闭（点击打开设置）".Translate();

            var text = "困意值 {0:0}%".Translate(Value);
            if (MW.Main.State == Main.WorkingState.Sleep)
            {
                text = "正在睡觉".Translate() + " · " + text;
                if (travelIntegration.IsPausedBySleep)
                    text += " · " + "旅行已暂停".Translate();
                if (Mode)
                {
                    var remainingHours = Math.Max(0, Value) * SleepHour * travelIntegration.SleepHourFactor / 100.0;
                    text += " · " + "预计还需约 {0:0.0} 小时".Translate(remainingHours);
                    if (travelIntegration.CampQualityTier > 0)
                        text += " · " + "露营安睡".Translate();
                }
            }
            else if (status?.Phase == TravelPhase.Travelling)
            {
                if (status.IsPaused)
                    text += " · " + "旅行暂停中".Translate();
                else
                    text += " · " + "旅行中".Translate() + " · " + "到点会先暂停旅行再睡".Translate();
            }
            else if (status is null)
            {
                text += " · " + "旅行状态未就绪".Translate();
            }

            if (FoodChange >= 1)
                text += " · " + "功能饮料 ×{0:0.#}".Translate(FoodChange);
            return text;
        }

        private string? GetTravelPhoneBadge()
        {
            if (!Enable)
                return null;
            if (MW.Main.State == Main.WorkingState.Sleep || nstate >= State.HSleepy)
                return "";
            return null;
        }


    }
}
