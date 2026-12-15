using AVFoundation;
using CoreGraphics;
using UIKit;

namespace BarcodeScanning;

public class BarcodeView : UIView
{
    private readonly CameraManager? _cameraManager;

    internal BarcodeView(CameraManager? cameraManager) : base()
    {
        _cameraManager = cameraManager;
    }

    internal void UpdateOrientation()
    {
        MainThread.BeginInvokeOnMainThread( () =>
        {
            var connection = _cameraManager?.PreviewLayer?.Connection;
            if (connection is null)
                return;

            UIInterfaceOrientation interfaceOrientation;
            if (OperatingSystem.IsIOSVersionAtLeast(16))
            {
                interfaceOrientation = Window?.WindowScene?.EffectiveGeometry.InterfaceOrientation ?? UIInterfaceOrientation.Portrait;
            }
            else
            {
                interfaceOrientation = Window?.WindowScene?.InterfaceOrientation ?? UIInterfaceOrientation.Portrait;
            }

            if (OperatingSystem.IsIOSVersionAtLeast(17))
            {
                nfloat targetAngle = interfaceOrientation switch
                {
                    UIInterfaceOrientation.LandscapeRight => (nfloat)0,
                    UIInterfaceOrientation.LandscapeLeft => (nfloat)180,
                    UIInterfaceOrientation.PortraitUpsideDown => (nfloat)270,
                    _ => (nfloat)90
                };

                if (connection.IsVideoRotationAngleSupported(targetAngle))
                {
                    connection.VideoRotationAngle = targetAngle;
                }
            }
            else
            {
                if (connection.SupportsVideoOrientation)
                {
                    connection.VideoOrientation = interfaceOrientation switch
                    {
                        UIInterfaceOrientation.LandscapeLeft => AVCaptureVideoOrientation.LandscapeLeft,
                        UIInterfaceOrientation.PortraitUpsideDown => AVCaptureVideoOrientation.PortraitUpsideDown,
                        UIInterfaceOrientation.LandscapeRight => AVCaptureVideoOrientation.LandscapeRight,
                        _ => AVCaptureVideoOrientation.Portrait
                    };
                }
            }
        });
    }

    public override void LayoutSubviews()
    {
        base.LayoutSubviews();

        if (this.Layer is not null)
        {
            if (_cameraManager?.ShapeLayer is not null)
                _cameraManager.ShapeLayer.Position = new CGPoint(this.Layer.Bounds.GetMidX(), this.Layer.Bounds.GetMidY());

            if (_cameraManager?.PreviewLayer is not null)
                _cameraManager.PreviewLayer.Frame = this.Layer.Bounds;
        }

        UpdateOrientation();
    }
}