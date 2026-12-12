namespace ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.Scripts;

/// <summary>
/// The version a move stamped. The mover adopts it so the next save echoes the version the move
/// superseded; the body never travels, because a move is gated on scripts write alone.
/// </summary>
public record ScriptMoveResponseDto(DateTimeOffset UpdatedAt);