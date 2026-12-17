namespace CadenceHub.Core.Abstractions;

/// <summary>The signed-in user, used for ownership and audit fields.</summary>
public interface ICurrentUser
{
    Guid? UserId { get; }

    bool IsAuthenticated { get; }

    bool IsInRole(string role);
}
