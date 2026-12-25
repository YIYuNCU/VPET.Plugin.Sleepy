using LinePutScript.Converter;
using LinePutScript.Localization.WPF;
using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using VPet_Simulator.Core;
using static System.Runtime.InteropServices.JavaScript.JSType;
using Panuon.WPF.UI;
using System.Diagnostics;
using System.Windows.Shapes;
using LinePutScript;

namespace VPET.Evian.Sleep
{
    /// <summary>
    /// winSetting.xaml 的交互逻辑
    /// </summary>
    public partial class winSetting : Window
    {
        Sleep vts;

        public winSetting(Sleep vts)
        {///前两行代码不可缺少
            InitializeComponent();
            this.vts = vts;
            vts.RefreshLLMAvailability();
            var llmVisibility = vts.LLMCheck ? Visibility.Visible : Visibility.Collapsed;
            LLMText.Visibility = llmVisibility;
            LLMEnable.Visibility = llmVisibility;
            Mul.Text = vts.variable.GetMul().ToString();
            Mode.IsChecked = vts.Mode;
            SwitchOn.IsChecked = vts.Enable;
            LLMEnable.IsChecked = vts.LLMEnable;
            if (vts.Mode)
            {
                SleepText.Visibility = Visibility.Visible;
                SleepTime.Visibility = Visibility.Visible;
                WakeText.Visibility = Visibility.Visible;
                WakeTime.Visibility = Visibility.Visible;
                SleepTime.Text = vts.SleepHour.ToString();
                WakeTime.Text = vts.AwakeHour.ToString();
            }
            else
            {
                Mul.Visibility = Visibility.Visible;
                MulText.Visibility = Visibility.Visible;
            }
            RefreshSleepStatus();
        }

        internal void RefreshSleepStatus()
        {
            if (vts is null)
                return;
            StatusBar.Value = Math.Clamp(vts.CurrentSleepiness, 0, 100);
            StatusText.Text = vts.GetTravelPhoneDescription();
        }

        private void Window_Closed(object sender, EventArgs e)
        {
            vts.winSetting = null;
        }
        private void Save_Click(object sender, RoutedEventArgs e)
        {
            if ((Mode.IsChecked == true) != vts.Mode)
            {
                vts.Mode = Mode.IsChecked == true;
                vts.MW.GameSavesData["Sleep"][(gbol)"Mode"] = vts.Mode; 
            }
            if (Mode.IsChecked == true)
            {
                if (vts.AwakeHour.ToString() != WakeTime.Text.ToString() && WakeTime.Text.Length != 0) 
                {
                    vts.AwakeHour = ParseHours(WakeTime.Text, vts.AwakeHour);
                    vts.MW.GameSavesData["Sleep"][(gdbe)"AwakeHour"] = vts.AwakeHour;
                }
                if (vts.SleepHour.ToString() != SleepTime.Text.ToString() && SleepTime.Text.Length != 0)
                {
                    vts.SleepHour = ParseHours(SleepTime.Text, vts.SleepHour);
                    vts.MW.GameSavesData["Sleep"][(gdbe)"SleepHour"] = vts.SleepHour;
                }
            }
            else if (int.TryParse(Mul.Text, out var multiple))
            {
                vts.variable.SetMul(Math.Max(1, Math.Abs(multiple)));
                vts.MW.GameSavesData["Sleep"][(gint)"Multiple"] = vts.variable.GetMul();
                vts.timepass = (0.0417 - vts.MW.GameSavesData.GameSave.Level / (1100 * 100)) * (vts.MW.GameSavesData.GameSave.StrengthMax / 100) / vts.variable.GetMul();
            }
            if ((SwitchOn.IsChecked == true) != vts.Enable)
            {
                vts.Enable = SwitchOn.IsChecked == true;
                vts.MW.GameSavesData["Sleep"][(gbol)"Enable"] = vts.Enable;
                if(vts.Enable)
                {
                    vts.ResetTimerClock();
                    vts.mUItimer.Start();
                }
                else
                {
                    vts.mUItimer.Stop();
                    vts.SleepyChange.Text = $"0.0/ht";
                }
            }
            vts.LLMEnable = vts.LLMCheck && LLMEnable.IsChecked == true;
            vts.MW.GameSavesData["Sleep"][(gbol)"LLMEnable"] = vts.LLMEnable;
            vts.RefreshTravelPhoneApp();
            Close();
        }

        private void Mode_Checked(object sender, RoutedEventArgs e)
        {
            if(Mode.IsChecked == true)
            {
                SleepText.Visibility = Visibility.Visible;
                SleepTime.Visibility = Visibility.Visible;
                WakeText.Visibility = Visibility.Visible;
                WakeTime.Visibility = Visibility.Visible;
                SleepTime.Text = vts.SleepHour.ToString();
                WakeTime.Text = vts.AwakeHour.ToString();
                Mul.Visibility = Visibility.Collapsed;
                MulText.Visibility = Visibility.Collapsed;
            }
            else
            {
                SleepText.Visibility = Visibility.Collapsed;
                SleepTime.Visibility = Visibility.Collapsed;
                WakeText.Visibility = Visibility.Collapsed;
                WakeTime.Visibility = Visibility.Collapsed;
                Mul.Visibility = Visibility.Visible;
                MulText.Visibility = Visibility.Visible;
            }
        }

        private void WakeTime_TextChanged(object sender, RoutedEventArgs e)
        {
            WakeTime.Text = ParseHours(WakeTime.Text, 0.17).ToString("0.##");
        }

        private void SleepTime_LostFocus(object sender, RoutedEventArgs e)
        {
            SleepTime.Text = ParseHours(SleepTime.Text, 0.17).ToString("0.##");
        }

        private void LLMEnable_Click(object sender, RoutedEventArgs e)
        {
            if (!vts.LLMCheck) return;
            vts.LLMEnable = LLMEnable.IsChecked == true;
        }

        private static double ParseHours(string text, double fallback)
        {
            return double.TryParse(text, out var value) && value >= 0.17 && value <= 24
                ? value
                : Math.Max(0.17, fallback);
        }
    }
}
