using System.ComponentModel.DataAnnotations;

namespace Models.Request;

public sealed class SaveFamilyFeedbackRequest
{
    [Required, StringLength(180, MinimumLength = 1)]
    public string Title { get; set; } = "";
    [Required, StringLength(8000, MinimumLength = 1)]
    public string Body { get; set; } = "";
    public int Version { get; set; }
    public Guid RequestId { get; set; }
}

public sealed class PublishFamilyFeedbackRequest
{
    [Range(1, int.MaxValue)]
    public int Version { get; set; }
}
