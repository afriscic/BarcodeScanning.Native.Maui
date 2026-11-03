using Android;
using Android.Content;
using Android.Graphics;
using Android.Views;
using Android.Widget;
using AndroidX.Camera.Core;
using AndroidX.Camera.Core.ResolutionSelector;
using AndroidX.Camera.View;
using AndroidX.Camera.View.Transform;
using AndroidX.Core.Content;
using AndroidX.Lifecycle;
using Java.Util.Concurrent;
using Microsoft.Maui.Platform;

using static Android.Views.ViewGroup;

using Color = Android.Graphics.Color;
using Paint = Android.Graphics.Paint;

namespace BarcodeScanning;

internal class CameraManager : IDisposable
{
    internal BarcodeView? BarcodeView { get => _barcodeView; }
    internal CameraView? CameraView { get => _cameraView; }
    internal PreviewView? PreviewView { get => _previewView; }

    internal CameraState? OpenedCameraState { get; set; }

    private readonly BarcodeAnalyzer? _barcodeAnalyzer;
    private readonly BarcodeView? _barcodeView;
    private readonly CameraView? _cameraView;
    private readonly Context? _context;
    private readonly IExecutorService? _analyzerExecutor;
    private readonly ImageView? _imageView;
    private readonly LifecycleCameraController? _cameraController;
    private readonly ILifecycleOwner? _lifecycleOwner;
    private readonly PreviewView? _previewView;
    private readonly RelativeLayout? _relativeLayout;
    private readonly CameraStateObserver? _cameraStateObserver;

    private ICameraInfo? _currentCameraInfo;
    private int _previewRefreshVersion;
    private bool _disposed;

    private const int aimRadius = 25;

    internal CameraManager(CameraView cameraView, Context context)
    {
        _context = context;
        _cameraView = cameraView;

        ILifecycleOwner? owner = null;
        if (_context is ILifecycleOwner)
            owner = _context as ILifecycleOwner;
        else if ((_context as ContextWrapper)?.BaseContext is ILifecycleOwner)
            owner = (_context as ContextWrapper)?.BaseContext as ILifecycleOwner;
        else if (Platform.CurrentActivity is ILifecycleOwner)
            owner = Platform.CurrentActivity as ILifecycleOwner;
        
        var executor = Executors.NewSingleThreadExecutor();

        _lifecycleOwner = owner;
        _analyzerExecutor = executor;

        _barcodeAnalyzer = new BarcodeAnalyzer(this);

        _cameraStateObserver = new CameraStateObserver(this, _cameraView);
        _cameraController = new LifecycleCameraController(_context)
        {
            TapToFocusEnabled = _cameraView?.TapToFocusEnabled ?? false,
            ImageAnalysisBackpressureStrategy = ImageAnalysis.StrategyKeepOnlyLatest
        };
        _cameraController.SetEnabledUseCases(CameraController.ImageAnalysis);
        _cameraController.ZoomState?.ObserveForever(_cameraStateObserver);
        _cameraController.InitializationFuture?.AddListener(new Java.Lang.Runnable(CameraStateObserverUpdate), ContextCompat.GetMainExecutor(_context));

        _previewView = new PreviewView(_context)
        {
            LayoutParameters = new RelativeLayout.LayoutParams(LayoutParams.MatchParent, LayoutParams.MatchParent)
        };
        _previewView.SetBackgroundColor(_cameraView?.BackgroundColor?.ToPlatform() ?? Color.Transparent);
        _previewView.SetImplementationMode(PreviewView.ImplementationMode.Compatible);
        _previewView.SetScaleType(PreviewView.ScaleType.FillCenter);
        
        using var layoutParams = new RelativeLayout.LayoutParams(LayoutParams.WrapContent, LayoutParams.WrapContent);
        layoutParams.AddRule(LayoutRules.CenterInParent);
        using var circleBitmap = Bitmap.CreateBitmap(2 * aimRadius, 2 * aimRadius, Bitmap.Config.Argb8888!);
        using var canvas = new Canvas(circleBitmap);
        canvas.DrawCircle(aimRadius, aimRadius, aimRadius, new Paint
        {
            AntiAlias = true,
            Color = _cameraView?.AimIndicatorColor.ToPlatform() ?? Color.Transparent
        }); 
        _imageView = new ImageView(_context)
        {
            LayoutParameters = layoutParams
        };
        _imageView.SetImageBitmap(circleBitmap);

        _relativeLayout = new RelativeLayout(_context)
        {
            LayoutParameters = new RelativeLayout.LayoutParams(LayoutParams.MatchParent, LayoutParams.MatchParent)
        };
        _relativeLayout.AddView(_previewView);

        _barcodeView = new BarcodeView(_context);
        _barcodeView.AddView(_relativeLayout);

        DeviceDisplay.Current.MainDisplayInfoChanged += MainDisplayInfoChangedAsync;
    }

    internal void Start()
    {
        _previewRefreshVersion++;
        if (!CanUseCamera())
            return;

        _previewView?.Controller = null;

        for (int i = 0; i < _previewView?.ChildCount; i++)
        {
            if (_previewView?.GetChildAt(i) is TextureView textureView) 
            {
                var canvas = textureView.LockCanvas();
                if (canvas is not null) 
                {
                    canvas.DrawColor(_cameraView?.BackgroundColor?.ToPlatform() ?? Color.Transparent);
                    textureView.UnlockCanvasAndPost(canvas);
                }
            }
        }

        if (OpenedCameraState?.GetType() != CameraState.Type.Closed)
            _cameraController?.Unbind();
        
        _cameraController?.ClearImageAnalysisAnalyzer();
        _cameraController?.SetImageAnalysisAnalyzer(_analyzerExecutor, _barcodeAnalyzer);

        UpdateResolution();
        UpdateCamera();
        UpdateSymbologies();
        UpdateTorch();

        _cameraController?.BindToLifecycle(_lifecycleOwner);
        _previewView?.Controller = _cameraController;
    }

    internal void Stop()
    {
        _previewRefreshVersion++;
        _cameraController?.Unbind();
        
        _currentCameraInfo?.CameraState?.RemoveObserver(_cameraStateObserver);
        _currentCameraInfo = null;
    }

    internal void UpdateAimMode()
    {
        if (_cameraView?.AimMode == true)
            _relativeLayout?.AddView(_imageView);
        else
            _relativeLayout?.RemoveView(_imageView);
    }

    internal void UpdateBackgroundColor()
    {
        _previewView?.SetBackgroundColor(_cameraView?.BackgroundColor?.ToPlatform() ?? Color.Transparent);
    }

    internal void UpdateCamera()
    {
        if (_cameraView?.CameraFacing == CameraFacing.Front)
            _cameraController?.CameraSelector = CameraSelector.DefaultFrontCamera;
        else
            _cameraController?.CameraSelector = CameraSelector.DefaultBackCamera;

        CameraStateObserverUpdate();
    }

    internal void UpdateCameraEnabled()
    {
        if (_cameraView?.CameraEnabled == true)
            Start();
        else
            Stop();
    }

    internal void UpdateResolution()
    {
        using var analysisStrategy = new ResolutionStrategy(Methods.TargetResolution(_cameraView?.CaptureQuality), ResolutionStrategy.FallbackRuleClosestHigherThenLower);
        using var resolutionBuilder = new ResolutionSelector.Builder();   
        resolutionBuilder.SetAllowedResolutionMode(ResolutionSelector.PreferHigherResolutionOverCaptureRate);
        resolutionBuilder.SetResolutionStrategy(analysisStrategy);
        resolutionBuilder.SetAspectRatioStrategy(AspectRatioStrategy.Ratio169FallbackAutoStrategy);
        var selector = resolutionBuilder.Build();

        _cameraController?.ImageAnalysisResolutionSelector = selector;
        _cameraController?.PreviewResolutionSelector = selector;
    }

    internal void UpdateSymbologies()
    {
        _barcodeAnalyzer?.UpdateSymbologies();
    }

    internal void UpdateTapToFocus() 
    {
        _cameraController?.TapToFocusEnabled = _cameraView?.TapToFocusEnabled ?? false;
    }

    internal void UpdateTorch()
    {
        _cameraController?.EnableTorch(_cameraView?.TorchOn ?? false);
    }

    internal void UpdateVibration()
    {
        if (_cameraView?.VibrationOnDetected == true && !Permissions.IsDeclaredInManifest(Manifest.Permission.Vibrate))
            MainThread.BeginInvokeOnMainThread(() => _cameraView.VibrationOnDetected = false);
    }

    internal void UpdateZoomFactor()
    {
        if (_cameraView is not null)
        {
            var factor = _cameraView.RequestZoomFactor;
            if (factor > 0)
            {
                factor = Math.Max(factor, _cameraView.MinZoomFactor);
                factor = Math.Min(factor, _cameraView.MaxZoomFactor);

                if (factor != _cameraView.CurrentZoomFactor)
                {
                    try
                    {
                        _cameraController?.SetZoomRatio(factor);
                    }
                    catch (Exception)
                    {
                        MainThread.BeginInvokeOnMainThread(() => _cameraView.RequestZoomFactor = 0);
                    }
                }
            }
        }
    }

    internal CoordinateTransform? GetCoordinateTransform(IImageProxy proxy)
    {
        var imageOutputTransform = new ImageProxyTransformFactory().GetOutputTransform(proxy);
        var previewOutputTransform = MainThread.InvokeOnMainThreadAsync(() => _previewView?.OutputTransform).GetAwaiter().GetResult();

        if (imageOutputTransform is not null && previewOutputTransform is not null)
            return new CoordinateTransform(imageOutputTransform, previewOutputTransform);
        else
            return null;
    }

    private void CameraStateObserverUpdate()
    {
        if (_disposed)
            return;

        _currentCameraInfo?.CameraState?.RemoveObserver(_cameraStateObserver);
        _currentCameraInfo = _cameraController?.CameraInfo;
        _currentCameraInfo?.CameraState?.ObserveForever(_cameraStateObserver);
    }

    private bool CanUseCamera()
    {
        return !_disposed && _cameraView?.CameraEnabled == true &&
            _previewView is not null && _previewView.Handle != IntPtr.Zero &&
            _cameraController is not null && _cameraController.Handle != IntPtr.Zero;
    }

    private async void MainDisplayInfoChangedAsync(object? sender, DisplayInfoChangedEventArgs e)
    {
        if (CanUseCamera() && OpenedCameraState?.GetType() == CameraState.Type.Open)
        {
            var refreshVersion = ++_previewRefreshVersion;
            _previewView?.Controller = null;
            await Task.Delay(100);

            // Stop, Start or Dispose may have invalidated this refresh while awaiting.
            if (refreshVersion != _previewRefreshVersion || !CanUseCamera())
                return;

            _previewView?.Controller = _cameraController;
        }
    }

    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
        if (!disposing || _disposed)
            return;

        _disposed = true;
        Stop();

        DeviceDisplay.Current.MainDisplayInfoChanged -= MainDisplayInfoChangedAsync;
        
        _cameraController?.ZoomState?.RemoveObserver(_cameraStateObserver);
        _currentCameraInfo?.CameraState?.RemoveObserver(_cameraStateObserver);

        _cameraController?.ClearImageAnalysisAnalyzer();

        _barcodeView?.RemoveAllViews();
        _relativeLayout?.RemoveAllViews();
        
        _barcodeView?.Dispose();
        _relativeLayout?.Dispose();
        _imageView?.Dispose();
        _previewView?.Dispose();
        _cameraController?.Dispose();
        _currentCameraInfo?.Dispose();
        _cameraStateObserver?.Dispose();
        _barcodeAnalyzer?.Dispose();
        _analyzerExecutor?.Dispose();
    }
}