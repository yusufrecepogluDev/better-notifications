namespace BetterNotifications
{
    /// <summary>The weather page's engine as the app holds it. Nothing runs by itself: the page asks when it is opened.</summary>
    partial class TrayApp
    {
        WeatherService weather;

        /// <summary>Before the island is set up, whose page shows it.</summary>
        void StartWeather()
        {
            weather = WeatherService.Current = new WeatherService(OnUi, SaveWeatherPlace);
            weather.Use(Settings);
        }

        /// <summary>Chosen or forgotten on the island. The settings window is told, or its next change would undo it.</summary>
        void SaveWeatherPlace(WeatherPlace place)
        {
            Settings.Weather = place;
            Apply();
            Tell(Note.Settings, Settings.Serialize());
        }
    }
}
