namespace TMS.Api.DTOs.Tasks;

public sealed class TaskStatusCountsDto
{
    public int ToDo { get; init; }
    public int InProgress { get; init; }
    public int Done { get; init; }
}
