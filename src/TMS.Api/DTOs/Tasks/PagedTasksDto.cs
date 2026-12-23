namespace TMS.Api.DTOs.Tasks;

public sealed class PagedTasksDto
{
    public List<TaskDto> Items { get; init; } = [];
    public int TotalCount { get; init; }
    public int Page { get; init; }
    public int PageSize { get; init; }
    public TaskStatusCountsDto StatusCounts { get; init; } = new();
}
