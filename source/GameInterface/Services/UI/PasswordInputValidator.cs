using Common.Network;
using System;

namespace GameInterface.Services.UI;

/// <summary>
/// Text-inquiry validation for a server password field.
/// </summary>
public static class PasswordInputValidator
{
    /// <summary>Renders, so call on the game thread.</summary>
    public static Tuple<bool, string> ValidatePasswordInput(string password)
    {
        if (ConnectionPassword.IsValid(password)) return Tuple.Create(true, string.Empty);

        string tooLong = CoopMenuTexts.PasswordTooLong(ConnectionPassword.MaxLength).ToString();
        return Tuple.Create(false, tooLong);
    }
}
