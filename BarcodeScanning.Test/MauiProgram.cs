using Microsoft.Extensions.Logging;

namespace BarcodeScanning.Test;

public static class MauiProgram
{
	public static MauiApp CreateMauiApp()
	{
		var builder = MauiApp.CreateBuilder();
		builder
			.UseMauiApp<App>()
			.ConfigureFonts(fonts => fonts.AddFont("OpenSans-Regular.ttf", "OpenSansRegular"))
			.UseBarcodeScanning();

#if DEBUG
		builder.Logging.AddDebug();
#endif

		return builder.Build();
	}
}
