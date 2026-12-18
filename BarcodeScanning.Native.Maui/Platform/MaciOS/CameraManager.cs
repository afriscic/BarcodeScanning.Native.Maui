using AVFoundation;
using CoreAnimation;
using CoreFoundation;
using CoreGraphics;
using Foundation;
using Microsoft.Maui.Platform;
using UIKit;

namespace BarcodeScanning;

internal class CameraManager : IDisposable
{
    internal AVCaptureVideoPreviewLayer? PreviewLayer { get => _previewLayer; }
    internal AVCaptureDeviceRotationCoordinator? RotationCoordinator { get => _rotationCoordinator; }
    internal BarcodeView? BarcodeView { get => _barcodeView; }
    internal CameraView? CameraView { get => _cameraView; }
    internal CAShapeLayer? ShapeLayer{ get => _shapeLayer; }

    private readonly AVCaptureVideoDataOutput? _videoDataOutput;
    private readonly AVCaptureVideoPreviewLayer? _previewLayer;
    private readonly AVCaptureSession? _captureSession;
    private readonly BarcodeAnalyzer? _barcodeAnalyzer;
    private readonly BarcodeView? _barcodeView;
    private readonly CameraView? _cameraView;
    private readonly CAShapeLayer? _shapeLayer;
    private readonly DispatchQueue? _cameraQueue;
    private readonly DispatchQueue? _dispatchQueue;
    private readonly NSObject? _subjectAreaChangedNotificaion;
    private readonly UITapGestureRecognizer? _uITapGestureRecognizer;

    private AVCaptureDevice? _captureDevice;
    private AVCaptureInput? _captureInput;
    private AVCaptureDeviceRotationCoordinator? _rotationCoordinator;
    private bool _disposed;

    private const int aimRadius = 8;

    internal CameraManager(CameraView cameraView)
    {
        _cameraView = cameraView;
        
        _captureSession = new AVCaptureSession();
        _barcodeAnalyzer = new BarcodeAnalyzer(this);
        _cameraQueue = new("com.barcodescanning.maui.cameraQueue");
        _dispatchQueue = new DispatchQueue("com.barcodescanning.maui.sessionQueue", new DispatchQueue.Attributes()
        {
            QualityOfService = DispatchQualityOfService.UserInitiated
        });
        _videoDataOutput = new AVCaptureVideoDataOutput()
        {
            AlwaysDiscardsLateVideoFrames = true
        };
        
        _uITapGestureRecognizer = new UITapGestureRecognizer(FocusOnTap);
        _subjectAreaChangedNotificaion = NSNotificationCenter.DefaultCenter.AddObserver(AVCaptureDevice.SubjectAreaDidChangeNotification, (n) => 
        {
            if (n.Name == AVCaptureDevice.SubjectAreaDidChangeNotification)
                ResetFocus();
        });

        _previewLayer = new AVCaptureVideoPreviewLayer(_captureSession)
        {
            BackgroundColor = _cameraView?.BackgroundColor?.ToPlatform().CGColor,
            VideoGravity = AVLayerVideoGravity.ResizeAspectFill
        };
        _shapeLayer = new CAShapeLayer()
        {
            Path = UIBezierPath.FromOval(new CGRect(-aimRadius, -aimRadius, 2 * aimRadius, 2 * aimRadius)).CGPath,
            FillColor = _cameraView?.AimIndicatorColor.ToPlatform().CGColor,
            StrokeColor = UIColor.Clear.CGColor,
            LineWidth = 0
        };
        
        _barcodeView = new BarcodeView(this);
        _barcodeView.Layer.AddSublayer(_previewLayer);
        _barcodeView.AddGestureRecognizer(_uITapGestureRecognizer);
    }

    internal void Start()
    {
        if (_disposed || _cameraView?.CameraEnabled != true)
            return;

        UpdateCamera();

        _dispatchQueue?.DispatchBarrierAsync(() =>
        {
            if (_disposed || _captureInput is null)
                return;

            if (_captureSession?.Running == true)
                _captureSession?.StopRunning();

            SetMultitaskingCameraAccess();

            if (_captureSession is not null &&
                _videoDataOutput is not null &&
                !_captureSession.Outputs.Contains(_videoDataOutput) &&
                _captureSession.CanAddOutput(_videoDataOutput))
            {
                _captureSession?.BeginConfiguration();
                _captureSession?.AddOutput(_videoDataOutput);
                _captureSession?.CommitConfiguration();
            }

            _videoDataOutput?.SetSampleBufferDelegate(null, null);
            _videoDataOutput?.SetSampleBufferDelegate(_barcodeAnalyzer, _cameraQueue);

            UpdateSymbologies();
            _captureSession?.StartRunning();
            UpdateTorch();
            UpdateZoomFactor();

            _barcodeView?.UpdateOrientation();
        });
    }

    internal void Stop()
    {
        if (_captureDevice is not null && _captureDevice.TorchActive)
            DeviceLock(() => _captureDevice.TorchMode = AVCaptureTorchMode.Off);

        _dispatchQueue?.DispatchBarrierAsync(() =>
        {
            if (_captureSession?.Running == true)
                _captureSession.StopRunning();
        });
    }

    internal void UpdateAimMode()
    {
        if (_cameraView?.AimMode == true && _shapeLayer is not null)
            _barcodeView?.Layer?.AddSublayer(_shapeLayer);
        else
            _shapeLayer?.RemoveFromSuperLayer();
    }

    internal void UpdateBackgroundColor()
    {
        _previewLayer?.BackgroundColor = _cameraView?.BackgroundColor?.ToPlatform().CGColor;
    }

    internal void UpdateCamera()
    {
        if (_disposed || _cameraView?.CameraEnabled != true)
            return;

        _dispatchQueue?.DispatchBarrierAsync(() =>
        {
            AVCaptureDevice? newDevice = null;
            if (_cameraView?.CameraFacing == CameraFacing.Front)
            {
                newDevice = AVCaptureDevice.GetDefaultDevice(AVCaptureDeviceType.BuiltInWideAngleCamera, AVMediaTypes.Video, AVCaptureDevicePosition.Front);
            }
            else
            {
                newDevice = AVCaptureDevice.GetDefaultDevice(AVCaptureDeviceType.BuiltInTripleCamera, AVMediaTypes.Video, AVCaptureDevicePosition.Back);
                newDevice ??= AVCaptureDevice.GetDefaultDevice(AVCaptureDeviceType.BuiltInDualWideCamera, AVMediaTypes.Video, AVCaptureDevicePosition.Back);
                newDevice ??= AVCaptureDevice.GetDefaultDevice(AVCaptureDeviceType.BuiltInDualCamera, AVMediaTypes.Video, AVCaptureDevicePosition.Back);
                newDevice ??= AVCaptureDevice.GetDefaultDevice(AVCaptureDeviceType.BuiltInWideAngleCamera, AVMediaTypes.Video, AVCaptureDevicePosition.Back);
            }
            newDevice ??= AVCaptureDevice.GetDefaultDevice(AVMediaTypes.Video);

            if (newDevice is null || _captureSession is null || _captureDevice == newDevice)
                return;

            // Only cache a camera after attaching its input, so a failed start can be retried.
            var input = AVCaptureDeviceInput.FromDevice(newDevice);
            if (input is null)
                return;

            _captureSession.BeginConfiguration();
            try
            {
                if (_captureInput is not null && _captureSession.Inputs.Contains(_captureInput))
                    _captureSession.RemoveInput(_captureInput);

                if (!_captureSession.CanAddInput(input))
                {
                    input.Dispose();
                    if (_captureInput is not null && _captureSession.CanAddInput(_captureInput))
                        _captureSession.AddInput(_captureInput);
                    else
                        ClearCamera();
                    return;
                }

                _captureSession.AddInput(input);
                _captureSession.SessionPreset = Methods.GetBestSupportedPreset(_captureSession, _cameraView?.CaptureQuality ?? CaptureQuality.Medium);
            }
            finally
            {
                _captureSession.CommitConfiguration();
            }

            ClearCamera();
            _captureDevice = newDevice;
            _captureInput = input;
            if (OperatingSystem.IsIOSVersionAtLeast(17))
                _rotationCoordinator = new AVCaptureDeviceRotationCoordinator(_captureDevice, _previewLayer);

            UpdateZoomFactor();
            ResetFocus();
        });
    }
    
    private void ClearCamera()
    {
        _rotationCoordinator?.Dispose();
        _rotationCoordinator = null;
        _captureInput?.Dispose();
        _captureInput = null;
        _captureDevice?.Dispose();
        _captureDevice = null;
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
        _dispatchQueue?.DispatchBarrierAsync(() => 
        {
            _captureSession?.BeginConfiguration();
            _captureSession?.SessionPreset = Methods.GetBestSupportedPreset(_captureSession, _cameraView?.CaptureQuality ?? CaptureQuality.Medium);
            _captureSession?.CommitConfiguration();
        });
    }

    internal void UpdateSymbologies()
    {
        _barcodeAnalyzer?.UpdateSymbologies();
    }
    
    internal void UpdateTapToFocus() {}

    internal void UpdateTorch()
    {
        if (_captureDevice is not null && _captureDevice.HasTorch && _captureDevice.TorchAvailable)
        {
            if (_cameraView?.TorchOn == true)
                DeviceLock(() => 
                {
                    if(_captureDevice.IsTorchModeSupported(AVCaptureTorchMode.On))
                        _captureDevice.TorchMode = AVCaptureTorchMode.On;
                });
            else
                DeviceLock(() =>
                {
                    if(_captureDevice.IsTorchModeSupported(AVCaptureTorchMode.Off))
                        _captureDevice.TorchMode = AVCaptureTorchMode.Off;
                });
        }
    }
    
    internal void UpdateVibration() {}

    internal void UpdateZoomFactor()
    {
        if (_cameraView is not null && _captureDevice is not null)
        {
            var minZoom = (float)_captureDevice.MinAvailableVideoZoomFactor;
            var maxZoom = (float)_captureDevice.MaxAvailableVideoZoomFactor;
            var switchZooms = _captureDevice.VirtualDeviceSwitchOverVideoZoomFactors?.Select(s => (float)s).ToArray() ?? [];

            MainThread.BeginInvokeOnMainThread(() =>
            {
                _cameraView.MinZoomFactor = minZoom;
                _cameraView.MaxZoomFactor = maxZoom;
                _cameraView.DeviceSwitchZoomFactor = switchZooms;
            });

            var factor = _cameraView.RequestZoomFactor;
            if (factor > 0)
            {
                factor = Math.Max(factor, minZoom);
                factor = Math.Min(factor, maxZoom);

                DeviceLock(() =>
                {
                    _captureDevice.VideoZoomFactor = factor;
                    MainThread.BeginInvokeOnMainThread(() => _cameraView.CurrentZoomFactor = factor);
                });
            }
        }
    }

    private void DeviceLock(Action action)
    {
        DispatchQueue.MainQueue.DispatchBarrierAsync(() =>
        {
            if (_captureDevice?.LockForConfiguration(out _) == true)
            {
                try
                {
                    action();
                }
                catch (Exception ex)
                {
                    Console.WriteLine(ex);      
                }
                finally
                {
                    _captureDevice?.UnlockForConfiguration();
                }
            }
        });
    }

    private void FocusOnTap()
    {
        if (_cameraView?.TapToFocusEnabled == true &&
            _captureDevice?.FocusPointOfInterestSupported == true &&
            _previewLayer is not null &&
            _uITapGestureRecognizer is not null)
        {
            DeviceLock(() =>
            {
                _captureDevice.FocusPointOfInterest = _previewLayer.CaptureDevicePointOfInterestForPoint(_uITapGestureRecognizer.LocationInView(_barcodeView));
                _captureDevice.FocusMode = AVCaptureFocusMode.AutoFocus;
                _captureDevice.SubjectAreaChangeMonitoringEnabled = true;
            });
        }
    }

    private void ResetFocus()
    {
        if (_captureDevice is not null)
        {
            DeviceLock(() => 
            {
                if (_captureDevice.IsFocusModeSupported(AVCaptureFocusMode.ContinuousAutoFocus))
                    _captureDevice.FocusMode = AVCaptureFocusMode.ContinuousAutoFocus;
                else if (_captureDevice.IsFocusModeSupported(AVCaptureFocusMode.AutoFocus))
                    _captureDevice.FocusMode = AVCaptureFocusMode.AutoFocus;
                
                _captureDevice.SubjectAreaChangeMonitoringEnabled = false;
            });
        }
    }

    private void SetMultitaskingCameraAccess()
    {
        if (OperatingSystem.IsMacCatalyst())
            return;

        #if IOS16_0_OR_GREATER
        #pragma warning disable CA1416 // Validate platform compatibility
            if (OperatingSystem.IsIOSVersionAtLeast(16) && _captureSession?.MultitaskingCameraAccessSupported == true)
            {
                _captureSession?.BeginConfiguration();
                _captureSession?.MultitaskingCameraAccessEnabled = true;
                _captureSession?.CommitConfiguration();
            }
        #pragma warning restore CA1416 // Validate platform compatibility
        #endif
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

        _dispatchQueue?.DispatchBarrierAsync(() =>
        {
            MainThread.BeginInvokeOnMainThread(() =>
            {
                if (_subjectAreaChangedNotificaion is not null)
                    NSNotificationCenter.DefaultCenter.RemoveObserver(_subjectAreaChangedNotificaion);
                if (_uITapGestureRecognizer is not null)
                    _barcodeView?.RemoveGestureRecognizer(_uITapGestureRecognizer);

                _videoDataOutput?.SetSampleBufferDelegate(null, null);
                
                _previewLayer?.RemoveFromSuperLayer();
                _shapeLayer?.RemoveFromSuperLayer();

                _barcodeView?.Dispose();
                _previewLayer?.Dispose();
                _shapeLayer?.Dispose();

                _captureSession?.Dispose();
                _videoDataOutput?.Dispose();
                _barcodeAnalyzer?.Dispose();
                ClearCamera();
                _uITapGestureRecognizer?.Dispose();
                _subjectAreaChangedNotificaion?.Dispose();
                _dispatchQueue?.Dispose();
                _cameraQueue?.Dispose();
            });
        });
    }
}
