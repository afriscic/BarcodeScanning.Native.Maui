namespace BarcodeScanning.Test
{
    public partial class ScanPage : ContentPage
    {
        private readonly BarcodeDrawable _drawable = new();
        private readonly List<string> qualitys = new();
        private int _appearance;

        public ScanPage()
        {
            InitializeComponent();

            BackButton.Text = "<";

            qualitys.Add("Low");
            qualitys.Add("Medium");
            qualitys.Add("High");
            qualitys.Add("Highest");

            Quality.ItemsSource = qualitys;
            if (DeviceInfo.Platform != DevicePlatform.MacCatalyst)
                Quality.Title = "Quality";

            Graphics.Drawable = _drawable;
        }

        protected override async void OnAppearing()
        {
            base.OnAppearing();
            var appearance = ++_appearance;
            if (await Methods.AskForRequiredPermissionAsync() && appearance == _appearance)
                Barcode.CameraEnabled = true;
        }

        protected override void OnDisappearing()
        {
            _appearance++;
            Barcode.CameraEnabled = false;
            base.OnDisappearing();
        }

        private void CameraView_OnDetectionFinished(object? sender, OnDetectionFinishedEventArg e)
        {
            _drawable.barcodeResults = e.BarcodeResults;
            Graphics.Invalidate();
        }
        
        private async void BackButton_Clicked(object? sender, EventArgs e)
        {
            await Shell.Current.GoToAsync("..");
        }

        private void CameraButton_Clicked(object? sender, EventArgs e)
        {
            if (Barcode.CameraFacing == CameraFacing.Back)
                Barcode.CameraFacing = CameraFacing.Front;
            else
                Barcode.CameraFacing = CameraFacing.Back;
        }

        private void TorchButton_Clicked(object? sender, EventArgs e)
        {
            if (Barcode.TorchOn)
                Barcode.TorchOn = false;
            else
                Barcode.TorchOn = true;
        }

        private void VibrateButton_Clicked(object? sender, EventArgs e)
        {
            if (Barcode.VibrationOnDetected)
                Barcode.VibrationOnDetected = false;
            else
                Barcode.VibrationOnDetected = true;
        }

        private void PauseButton_Clicked(object? sender, EventArgs e)
        {
            if (Barcode.PauseScanning)
                Barcode.PauseScanning = false;
            else
                Barcode.PauseScanning = true;
        }

        private void Quality_SelectedIndexChanged(object? sender, EventArgs e)
        {
            if (sender is Picker picker && picker.SelectedIndex >= 0 && picker.SelectedIndex < qualitys.Count)
                Barcode.CaptureQuality = (CaptureQuality)picker.SelectedIndex;
        }

        private class BarcodeDrawable : IDrawable
        {
            public IReadOnlySet<BarcodeResult>? barcodeResults;
            public void Draw(ICanvas canvas, RectF dirtyRect)
            {
                if (barcodeResults is not null && barcodeResults.Count > 0)
                {
                    canvas.StrokeSize = 15;
                    canvas.StrokeColor = Colors.Red;
                    var scale = 1 / canvas.DisplayScale;
                    canvas.Scale(scale, scale);

                    foreach (var barcode in barcodeResults)
                    {
                        canvas.DrawRectangle(barcode.PreviewBoundingBox);
                    }
                }
            }
        }
    }
}