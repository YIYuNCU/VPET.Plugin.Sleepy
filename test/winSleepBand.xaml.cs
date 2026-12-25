using System;
using System.Windows;
using System.Windows.Input;

namespace VPET.Evian.Sleep
{
    public partial class winSleepBand : Window
    {
        private readonly Sleep vts;

        public winSleepBand(Sleep vts)
        {
            InitializeComponent();
            this.vts = vts;
            RefreshSleepStatus();
        }

        internal void RefreshSleepStatus()
        {
            if (vts is null)
                return;
            var value = Math.Clamp(vts.CurrentSleepiness, 0, 100);
            StatusBar.Value = value;
            StatusText.Text = vts.GetTravelPhoneDescription();
            PercentText.Text = $"{value:0}%";
        }

        private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.LeftButton == MouseButtonState.Pressed)
                DragMove();
        }

        private void Close_Click(object sender, RoutedEventArgs e) => Close();

        private void Window_Closed(object? sender, EventArgs e)
        {
            if (ReferenceEquals(vts.winBand, this))
                vts.winBand = null;
        }
    }
}
