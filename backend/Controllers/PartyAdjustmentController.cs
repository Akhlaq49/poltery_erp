using Poultry.Api.Http;
using Poultry.Domain;
using Poultry.Infrastructure.Erp;

/// <summary>app/api/party-adjustments</summary>
internal static class PartyAdjustmentController
{
    private static IResult Fail(Exception e, string log, string fallback, bool notFoundIs404 = false)
    {
        if (e is PartyAdjustmentError)
            return Req.Error(e.Message, notFoundIs404 && e.Message == "Party adjustment not found" ? 404 : 400);
        if (e.Message == "Unauthorized")
            return Req.Error("Unauthorized", 401);
        if (e.Message == "Forbidden")
            return Req.Error("Forbidden", 403);
        Console.Error.WriteLine(log + e.Message);
        return Req.Error(Api.PrismaMessage(e, fallback), 500);
    }

    public static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/party-adjustments", Api.Handle(async r =>
        {
            try
            {
                var user = await r.SessionAsync();
                if (user is null)
                    return Req.Error("Unauthorized", 401);
                if (!Access.Has(user, Resources.Ledger, "canView") && !Access.Has(user, Resources.Ledger, "canEdit"))
                    return Req.Error("Forbidden", 403);
                var journalNumber = r.Query("journalNumber");
                if (string.IsNullOrEmpty(journalNumber))
                    return Req.Error("Journal number is required", 400);
                var result = await r.Db.TransactionAsync(async db =>
                {
                    var mode = await db.ScalarAsync<string>(
                        """SELECT mode FROM "JournalEntry" WHERE "journalNumber" = @journalNumber AND "journalType" = 'ADJUSTMENT' AND "isArchived" = FALSE LIMIT 1""",
                        new { journalNumber });
                    return mode is null ? null : await PartyAdjustmentService.GetAsync(db, journalNumber, mode);
                });
                return result is null ? Req.Error("Party adjustment not found", 404) : Req.Json(result);
            }
            catch (Exception e)
            {
                return Fail(e, "GET /api/party-adjustments error: ", "Failed to fetch party adjustment");
            }
        }));

        api.MapPost("/party-adjustments", Api.Handle(async r =>
        {
            try
            {
                var user = await r.RequirePermissionAsync(Resources.Ledger, "canCreate");
                var b = await r.BodyAsync();
                var mode = BusinessModes.Parse(b.Str("mode")) ?? throw new PartyAdjustmentError("Mode is required and must be an active business mode");
                var input = PartyAdjustmentService.Normalize(b, mode);
                var result = await r.Db.TransactionAsync(db => PartyAdjustmentService.CreateAsync(db, input, user.Id));
                return Req.Json(result, 201);
            }
            catch (Exception e)
            {
                return Fail(e, "POST /api/party-adjustments error: ", "Failed to create party adjustment");
            }
        }));

        api.MapPut("/party-adjustments", Api.Handle(async r =>
        {
            try
            {
                var user = await r.RequirePermissionAsync(Resources.Ledger, "canEdit");
                var b = await r.BodyAsync();
                var journalNumber = b.Get("journalNumber") is string jn && jn.Trim().Length > 0 ? jn.Trim()
                    : b.Get("id") is string id && id.Trim().Length > 0 ? id.Trim() : "";
                if (journalNumber.Length == 0)
                    return Req.Error("Journal number is required", 400);
                var mode = await r.Db.ScalarAsync<string>(
                    """SELECT mode FROM "JournalEntry" WHERE "journalNumber" = @journalNumber AND "journalType" = 'ADJUSTMENT' AND "isArchived" = FALSE LIMIT 1""",
                    new { journalNumber });
                if (mode is null)
                    return Req.Error("Party adjustment not found", 404);
                var withMode = new JsObject();
                foreach (var (k, v) in b)
                    withMode[k] = v;
                withMode["mode"] = mode;
                var input = PartyAdjustmentService.Normalize(withMode, mode, allowZeroAmount: true);
                var result = await r.Db.TransactionAsync(db => PartyAdjustmentService.UpdateAsync(db, journalNumber, input, user.Id));
                return Req.Json(result);
            }
            catch (Exception e)
            {
                return Fail(e, "PUT /api/party-adjustments error: ", "Failed to update party adjustment", notFoundIs404: true);
            }
        }));
    }
}
