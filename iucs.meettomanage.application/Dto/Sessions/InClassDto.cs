namespace iucs.meettomanage.application.Dto.Sessions
{
    public record InClassPersonDto(string Name, string Role);

    public record InClassDto(int Total, IReadOnlyList<InClassPersonDto> People);
}
