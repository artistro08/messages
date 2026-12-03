using GMessages.Protocol.Proto;

namespace GMessages.Presentation.Messaging;

/// <summary>
/// Holds 1 person in a conversation.
/// </summary>
/// <param name="FullName">The full name, or empty.</param>
/// <param name="FirstName">The first name, or empty.</param>
/// <param name="AvatarHexColor">The avatar color as hex, or empty.</param>
/// <param name="IsMe">True for the owner of the phone.</param>
/// <param name="FormattedNumber">The phone number as shown, or null.</param>
public sealed record ParticipantInfo(string Id, string FullName, string FirstName, string AvatarHexColor, bool IsMe, string? FormattedNumber)
{
    /// <summary>Gets the raw phone number that names this participant in typing events, or empty.</summary>
    public string Number { get; init; } = string.Empty;

    /// <summary>
    /// Gets whether the phone shows this participant. The number of a one-on-one chat comes from a visible participant.
    /// </summary>
    public bool IsVisible { get; init; }

    /// <summary>
    /// Copies the fields that the app needs from a protocol participant.
    /// </summary>
    /// <param name="participant">The protocol participant.</param>
    /// <returns>The slim record.</returns>
    public static ParticipantInfo From(Participant participant)
    {
        ArgumentNullException.ThrowIfNull(participant);

        return new ParticipantInfo(
            participant.ID?.ParticipantID ?? string.Empty,
            participant.FullName,
            participant.FirstName,
            participant.AvatarHexColor,
            participant.IsMe,
            string.IsNullOrEmpty(participant.FormattedNumber) ? null : participant.FormattedNumber)
        {
            Number    = participant.ID?.Number ?? string.Empty,
            IsVisible = participant.IsVisible,
        };
    }
}
