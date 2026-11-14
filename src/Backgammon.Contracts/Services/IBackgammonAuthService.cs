using Backgammon.Contracts.Dto;
using MagicOnion;

namespace Backgammon.Contracts.Services
{
    /// <summary>
    /// Unary identity service. Called before the hub connection is opened, because the
    /// bearer token it returns is what authenticates the hub.
    /// </summary>
    public interface IBackgammonAuthService : IService<IBackgammonAuthService>
    {
        /// <summary>
        /// Creates or resumes the account derived from the device identifier and
        /// returns a short-lived access token.
        /// </summary>
        UnaryResult<LoginResponse> GuestLoginAsync(GuestLoginRequest request);

        /// <summary>Changes the caller's display name.</summary>
        UnaryResult<SetDisplayNameResponse> SetDisplayNameAsync(SetDisplayNameRequest request);

        /// <summary>Deletes the caller's account and all associated data (Google Play requirement).</summary>
        UnaryResult<DeleteAccountResponse> DeleteAccountAsync(DeleteAccountRequest request);
    }
}
