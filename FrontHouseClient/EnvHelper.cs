using DotNetEnv;

public static class EnvHelper
{
	static EnvHelper()
	{
		// Automatically load `.env` file when the class is first used
		try
		{
			Env.Load(); // Loads from .env in working directory
		}
		catch (Exception ex)
		{
			Console.WriteLine($"[ENV] Warning: .env not loaded: {ex.Message}");
		}
	}

	public static string Require(string key)
	{
		var value = Env.GetString(key);
		if (string.IsNullOrWhiteSpace(value))
			throw new InvalidOperationException($"Missing required environment variable: {key}");
		return value;
	}

	public static string Get(string key, string fallback = "")
	{
		var value = Env.GetString(key);
		return string.IsNullOrWhiteSpace(value) ? fallback : value;
	}

	public static double GetDouble(string key, double fallback)
	{
		var value = Env.GetString(key);
		if (double.TryParse(value, out var result)) return result;

		Console.WriteLine($"[ENV] Warning: {key} is not a valid number. Using fallback: {fallback}");
		return fallback;
	}

	public static int GetInt(string key, int fallback)
	{
		var value = Env.GetString(key);
		if (int.TryParse(value, out var result)) return result;

		Console.WriteLine($"[ENV] Warning: {key} is not a valid integer. Using fallback: {fallback}");
		return fallback;
	}

	// get bool
	public static bool GetBool(string key, bool fallback)
	{
		var value = Env.GetString(key);
		if (bool.TryParse(value, out var result)) return result;

		Console.WriteLine($"[ENV] Warning: {key} is not a valid boolean. Using fallback: {fallback}");
		return fallback;
	}
}
