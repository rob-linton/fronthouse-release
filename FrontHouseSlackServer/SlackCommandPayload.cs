using Microsoft.AspNetCore.Mvc;

public class SlackCommandPayload
{
	[FromForm(Name = "user_id")]
	public string? UserId { get; set; }

	[FromForm(Name = "user_name")]
	public string? UserName { get; set; }

	[FromForm(Name = "command")]
	public string? Command { get; set; }

	[FromForm(Name = "text")]
	public string? Text { get; set; }

	[FromForm(Name = "channel_id")]
	public string? ChannelId { get; set; }

	[FromForm(Name = "response_url")]
	public string? ResponseUrl { get; set; }

	[FromForm(Name = "channel_name")]
	public string? ChannelName { get; set; }
}
