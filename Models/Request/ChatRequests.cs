using System.ComponentModel.DataAnnotations;

namespace Models.Request;

public class OpenChatChannelRequest
{
    [Required]
    public Guid StudentId { get; set; }

    [Required]
    public Guid UserId { get; set; }
}

public class SendChatMessageRequest
{
    [Required]
    [MaxLength(2000)]
    public string Text { get; set; } = null!;
}
