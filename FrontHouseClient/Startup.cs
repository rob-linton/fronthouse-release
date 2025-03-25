public class Startup
{
	public void Configure(IApplicationBuilder app, IWebHostEnvironment env)
	{
		app.UseWebSockets();
		app.UseMiddleware<ProxyMiddleware>();
	}
}
