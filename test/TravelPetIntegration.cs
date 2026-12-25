using System;
using System.Diagnostics;
using System.IO;
using LinePutScript.Localization.WPF;
using VPet.TravelPet.Interface;

namespace VPET.Evian.Sleep
{
    /// <summary>
    /// 通过旅行桌宠公开的 <see cref="ITravelPetApi"/> 协调睡眠与旅行。
    /// 不读取旅行存档，不对旅行插件使用反射；接口不可用时完全沿用原有行为。
    /// </summary>
    internal sealed class TravelPetIntegration
    {
        private static readonly TimeSpan FailureLogInterval = TimeSpan.FromMinutes(1);
        private const string SleepPhoneAppId = "evian.sleep.band";
        private const string SleepPhoneAppIconResource = "VPET.Evian.Sleep.icon.png";
        private static readonly (string Id, int Tier, double Factor)[] TentQualities =
        {
            ("BasicTent", 1, 0.92),
            ("StandardTent", 2, 0.84),
            ("AdvancedTent", 3, 0.75),
        };
        private static readonly byte[]? SleepPhoneAppIcon = LoadPhoneAppIcon();

        private readonly Func<ITravelPetApi?> resolveApi;
        private readonly Func<object> getCurrentSave;
        private bool pausedBySleep;
        private string? pausedTripId;
        private object? pausedSave;
        private DateTime lastPauseFailureLogUtc = DateTime.MinValue;
        private ITravelPetApi? eventApi;
        private ITravelPetApi? phoneAppApi;
        private PhoneAppItem? phoneApp;
        private bool phoneAppRegistered;
        private string? lastPhoneAppDescription;
        private string? lastPhoneAppBadge;
        private bool? lastPhoneAppVisible;
        private DateTime lastPhoneAppFailureLogUtc = DateTime.MinValue;

        /// <summary>旅行 API 状态、暂停、返回空闲或切换存档时触发；可能来自非 UI 线程。</summary>
        public event Action? Changed;

        public TravelPetIntegration(Func<ITravelPetApi?> resolveApi, Func<object> getCurrentSave)
        {
            this.resolveApi = resolveApi;
            this.getCurrentSave = getCurrentSave;
        }

        /// <summary>旅行正在赶路或剧情中，且没有被暂停。用于推迟日程/AutoWork 的恢复。</summary>
        public bool IsTravelRunning
        {
            get
            {
                var status = TryGetStatus();
                return status is
                {
                    Phase: TravelPhase.Travelling or TravelPhase.Story,
                    IsPaused: false
                };
            }
        }

        /// <summary>本次睡眠是否由 Sleep 暂停了一趟旅行。</summary>
        public bool IsPausedBySleep => pausedBySleep;

        /// <summary>本次睡眠期间由旅行背包帐篷提供的休息档位（0 表示没有）。</summary>
        public int CampQualityTier { get; private set; }

        /// <summary>本次睡眠时长系数；没有帐篷时为 1。</summary>
        public double SleepHourFactor { get; private set; } = 1.0;

        public TravelStatusSnapshot? GetStatusSnapshot() => TryGetStatus();

        /// <summary>
        /// 在进入睡眠前调用。返回 true 表示可以继续睡觉；false 表示本 tick 先不睡，下个 tick 再重试。
        /// </summary>
        public bool TryPrepareSleep()
        {
            ClearOwnership();

            var api = ResolveApi();
            if (api is null || !api.IsReady)
                return true;

            TravelStatusSnapshot? status;
            try
            {
                status = api.GetStatus();
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"Sleep: 读取旅行状态失败，沿用原有睡眠行为：{ex.Message}");
                return true;
            }

            if (status is null || !IsActivePhase(status.Phase) || status.IsPaused)
                return true;

            TravelActionResult? result;
            try
            {
                // 与旅行 DLC 自带的冲突原因使用同一文本，避免随后被其冲突检测再次改写暂停原因。
                result = api.PauseTrip("正在睡觉".Translate());
            }
            catch (Exception ex)
            {
                LogPauseFailure(ex.Message);
                return false;
            }

            if (result?.Ok == true)
            {
                pausedBySleep = true;
                pausedTripId = status.TripId;
                pausedSave = getCurrentSave();
                if (status.Phase == TravelPhase.Travelling)
                    DetectCampQuality(status.BackpackTools);
                return true;
            }

            LogPauseFailure(result?.Message ?? "(no result)");
            return false;
        }

        /// <summary>
        /// 在 Sleep 自己唤醒桌宠后调用。只尝试恢复本插件刚才暂停的同一趟旅行，且只尝试一次。
        /// </summary>
        public void ResumeAfterSleep()
        {
            if (!pausedBySleep)
                return;

            string? ownedTripId = pausedTripId;
            object? ownedSave = pausedSave;
            ClearOwnership();

            var api = ResolveApi();
            if (api is null || !api.IsReady)
                return;

            TravelStatusSnapshot? status;
            try
            {
                status = api.GetStatus();
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"Sleep: 读取旅行状态失败，不自动继续旅行：{ex.Message}");
                return;
            }

            if (status is null
                || !ReferenceEquals(getCurrentSave(), ownedSave)
                || !string.Equals(status.TripId, ownedTripId, StringComparison.Ordinal)
                || !IsActivePhase(status.Phase)
                || !status.IsPaused)
            {
                return;
            }

            try
            {
                var result = api.ResumeTrip();
                if (result?.Ok != true)
                    Trace.WriteLine($"Sleep: 自动继续旅行失败：{result?.Code} {result?.Message}");
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"Sleep: 自动继续旅行异常：{ex.Message}");
            }
        }

        /// <summary>
        /// 在旅行手机的「其他软件」中注册/刷新 Sleep 的入口。所有参数由 Sleep 生成；本方法只负责
        /// 公开接口的注册、去重通知与 API 实例替换处理。
        /// </summary>
        public void RefreshPhoneApp(string description, string? badgeText, bool visible, Action openSettings)
        {
            var api = ResolveApi();
            AttachEvents(api);
            if (!ReferenceEquals(api, phoneAppApi))
            {
                if (phoneAppApi is not null && phoneAppRegistered)
                    UnregisterPhoneApp(phoneAppApi);
                phoneAppApi = api;
                phoneApp = null;
                phoneAppRegistered = false;
                lastPhoneAppDescription = null;
                lastPhoneAppBadge = null;
                lastPhoneAppVisible = null;
            }

            if (api is null)
                return;

            phoneApp ??= new PhoneAppItem
            {
                Id = SleepPhoneAppId,
                Title = "睡眠手环".Translate(),
                IconBytes = SleepPhoneAppIcon,
                FallbackGlyph = "Zz",
                AccentColor = "#5B6CCB",
                Order = 100,
            };

            phoneApp.Description = description;
            phoneApp.BadgeText = badgeText;
            phoneApp.IsVisible = visible;
            phoneApp.OnClick = openSettings;

            if (!phoneAppRegistered)
            {
                try
                {
                    api.RegisterPhoneApp(phoneApp);
                    phoneAppRegistered = true;
                    MarkPhoneAppNotified(description, badgeText, visible);
                }
                catch (Exception ex)
                {
                    LogPhoneAppFailure("注册", ex);
                }
                return;
            }

            if (lastPhoneAppDescription == description
                && lastPhoneAppBadge == badgeText
                && lastPhoneAppVisible == visible)
                return;

            try
            {
                api.NotifyPhoneAppsChanged();
                MarkPhoneAppNotified(description, badgeText, visible);
            }
            catch (Exception ex)
            {
                LogPhoneAppFailure("刷新", ex);
            }
        }

        public void Reset()
        {
            AttachEvents(null);
            if (phoneAppApi is not null && phoneAppRegistered)
                UnregisterPhoneApp(phoneAppApi);
            phoneAppApi = null;
            phoneApp = null;
            phoneAppRegistered = false;
            lastPhoneAppDescription = null;
            lastPhoneAppBadge = null;
            lastPhoneAppVisible = null;
            ClearOwnership();
            lastPauseFailureLogUtc = DateTime.MinValue;
            lastPhoneAppFailureLogUtc = DateTime.MinValue;
        }

        private void AttachEvents(ITravelPetApi? api)
        {
            if (ReferenceEquals(api, eventApi))
                return;
            if (eventApi is not null)
            {
                try
                {
                    eventApi.StateChanged -= HandleApiChanged;
                    eventApi.SaveReloaded -= HandleApiChanged;
                    eventApi.Paused -= HandleApiPaused;
                    eventApi.ReturnedToIdle -= HandleApiChanged;
                }
                catch (Exception ex)
                {
                    Trace.WriteLine($"Sleep: 取消旅行事件订阅失败：{ex.Message}");
                }
            }
            eventApi = api;
            if (api is null)
                return;
            try
            {
                api.StateChanged += HandleApiChanged;
                api.SaveReloaded += HandleApiChanged;
                api.Paused += HandleApiPaused;
                api.ReturnedToIdle += HandleApiChanged;
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"Sleep: 订阅旅行事件失败：{ex.Message}");
            }
        }

        private void HandleApiChanged() => RaiseChanged();
        private void HandleApiPaused(string reason) => RaiseChanged();

        private void RaiseChanged()
        {
            try
            {
                Changed?.Invoke();
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"Sleep: 刷新旅行手机失败：{ex.Message}");
            }
        }

        private ITravelPetApi? ResolveApi()
        {
            try
            {
                return resolveApi();
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"Sleep: 解析旅行接口失败：{ex.Message}");
                return null;
            }
        }

        private TravelStatusSnapshot? TryGetStatus()
        {
            var api = ResolveApi();
            if (api is null || !api.IsReady)
                return null;

            try
            {
                return api.GetStatus();
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"Sleep: 读取旅行状态失败：{ex.Message}");
                return null;
            }
        }

        private void LogPauseFailure(string message)
        {
            var now = DateTime.UtcNow;
            if (now - lastPauseFailureLogUtc < FailureLogInterval)
                return;

            lastPauseFailureLogUtc = now;
            Trace.WriteLine($"Sleep: 暂停旅行失败，本 tick 暂不入睡：{message}");
        }

        private void ClearOwnership()
        {
            pausedBySleep = false;
            pausedTripId = null;
            pausedSave = null;
            CampQualityTier = 0;
            SleepHourFactor = 1.0;
        }

        private void DetectCampQuality(IReadOnlyDictionary<string, int>? tools)
        {
            if (tools is null)
                return;

            foreach (var (id, tier, factor) in TentQualities)
            {
                if (!tools.TryGetValue(id, out int count) || count <= 0 || tier <= CampQualityTier)
                    continue;
                CampQualityTier = tier;
                SleepHourFactor = factor;
            }
        }

        private void MarkPhoneAppNotified(string description, string? badgeText, bool visible)
        {
            lastPhoneAppDescription = description;
            lastPhoneAppBadge = badgeText;
            lastPhoneAppVisible = visible;
        }

        private void UnregisterPhoneApp(ITravelPetApi api)
        {
            try
            {
                api.UnregisterPhoneApp(SleepPhoneAppId);
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"Sleep: 注销睡眠手环失败：{ex.Message}");
            }
        }

        private void LogPhoneAppFailure(string action, Exception ex)
        {
            var now = DateTime.UtcNow;
            if (now - lastPhoneAppFailureLogUtc < FailureLogInterval)
                return;

            lastPhoneAppFailureLogUtc = now;
            Trace.WriteLine($"Sleep: 睡眠手环{action}失败：{ex.Message}");
        }

        private static byte[]? LoadPhoneAppIcon()
        {
            try
            {
                using var stream = typeof(TravelPetIntegration).Assembly.GetManifestResourceStream(SleepPhoneAppIconResource);
                if (stream is null)
                    return null;
                using var buffer = new MemoryStream();
                stream.CopyTo(buffer);
                return buffer.ToArray();
            }
            catch
            {
                return null;
            }
        }

        private static bool IsActivePhase(TravelPhase phase) =>
            phase is TravelPhase.Travelling or TravelPhase.Story;
    }
}
