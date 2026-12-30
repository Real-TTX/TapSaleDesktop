using TapSale.Core.Infrastructure;
using TapSale.Core.Models;

namespace TapSale.Core.Business;

/// <summary>
/// "Teilen": the people of a list. Who may see a list is decided by the host, so every call here needs it (nothing of it is queued). The owner adds, changes
/// and removes people; somebody a list is shared with may leave it.
/// </summary>
public static class MemberService
{
    public static Task<IReadOnlyList<ListMember>> ListAsync(ListKey key, CancellationToken ct = default) =>
        CallAsync<IReadOnlyList<ListMember>>(key, AccessPolicy.ListAction.SeeMembers, async client => await client.MembersAsync(key.ListId, ct));

    /// <summary>Shares the list with somebody, named by their e-mail or sign-in name.</summary>
    public static async Task<ListMember> AddAsync(ListKey key, string person, ListRole role, CancellationToken ct = default)
    {
        person = person.Trim();
        if (person.Length == 0)
        {
            throw new BusinessException(T("Bitte die E-Mail oder den Anmeldenamen angeben.", "Please enter the e-mail or the sign-in name."), nameof(MemberInput.Person));
        }

        EnsureGivable(role);
        return Changed(key, await CallAsync(key, AccessPolicy.ListAction.Share, client => client.AddMemberAsync(key.ListId, new MemberInput { Person = person, Role = role }, ct)));
    }

    public static async Task<ListMember> SetRoleAsync(ListKey key, string personId, ListRole role, CancellationToken ct = default)
    {
        EnsureGivable(role);
        return Changed(key, await CallAsync(key, AccessPolicy.ListAction.Share, client => client.SetRoleAsync(key.ListId, personId, role, ct)));
    }

    public static async Task RemoveAsync(ListKey key, string personId, CancellationToken ct = default) =>
        Changed(key, await CallAsync(key, AccessPolicy.ListAction.Share, async client =>
        {
            await client.RemoveMemberAsync(key.ListId, personId, ct);
            return true;
        }));

    /// <summary>Leaves a list somebody else shared. While sales of it are not sent yet it is refused: the host would not take them any more.</summary>
    public static async Task LeaveAsync(ListKey key, CancellationToken ct = default)
    {
        if (TapSaleStore.Read(store => store.OutboxOf(key).Count) > 0)
        {
            throw new BusinessException(T("Verkäufe dieser Liste sind noch nicht übertragen. Warte, bis sie beim Server sind.", "Sales of this list are not transferred yet. Wait until the server has them."));
        }

        var me = ListService.Get(key).Connection.PersonId;
        Changed(key, await CallAsync(key, AccessPolicy.ListAction.Leave, async client =>
        {
            await client.RemoveMemberAsync(key.ListId, me, ct);
            return true;
        }));
    }

    /// <summary>Nobody else becomes the owner.</summary>
    private static void EnsureGivable(ListRole role)
    {
        if (role is not (ListRole.Seller or ListRole.Manager))
        {
            throw new BusinessException(T("Diese Rolle kann nicht vergeben werden.", "This role cannot be given."), nameof(MemberInput.Role));
        }
    }

    private static TResult Changed<TResult>(ListKey key, TResult result)
    {
        SyncService.Kick(key.ConnectionId);
        return result;
    }

    private static async Task<TResult> CallAsync<TResult>(ListKey key, AccessPolicy.ListAction action, Func<AppApiClient, Task<TResult>> call)
    {
        var entry = ListService.Get(key);
        AccessPolicy.EnsureMay(entry, action);
        AccessPolicy.EnsureConnectionAllowed(entry.Connection.Kind);
        if (entry.Connection.IsSignedOut || await Task.Run(() => ConnectionService.ReadToken(entry.Connection)) is not { } token)
        {
            throw new BusinessException(ConnectionService.IsLocked(entry.Connection) ? ConnectionService.KeyringLocked : F("Du bist bei {0} abgemeldet. Melde dich neu an (Einstellungen › Verbindungen).", "You are signed out of {0}. Sign in again (Settings › Connections).",
                ConnectionService.NameOf(entry.Connection)));
        }

        try
        {
            using var client = AppApiClient.Create(entry.Connection.Kind, entry.Connection.ServerUrl, token);
            return await call(client);
        }
        catch (ApiException exception)
        {
            if (exception.Failure == ApiFailure.SignedOut)
            {
                ConnectionService.SignedOut(entry.Connection.Id);
            }

            throw new BusinessException(exception.Code switch
            {
                "person_unknown" => T("Dieses Konto gibt es hier nicht. Die Person muss sich zuerst anmelden; schreibe ihre E-Mail oder ihren Anmeldenamen genau so, wie sie dort heißt.",
                    "There is no such account here. The person has to sign up first; write their e-mail or sign-in name exactly as it is there."),
                "already_member" => T("Mit dieser Person ist die Verkaufsliste schon geteilt.", "The sale list is shared with this person already."),
                _ => exception.Message,
            }, FieldOf(exception));
        }
    }

    private static string? FieldOf(ApiException exception) => exception.Code is "person_unknown" or "already_member"
        ? nameof(MemberInput.Person)
        : exception.Field;
}
