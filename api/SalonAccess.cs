using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Npgsql;

static class SalonAccess
{
    const string AccessKey = "StudioBook.SalonAccess";
    enum Scope { Session, ChangePassword, ReadAgenda, Logout }
    sealed record Access(string SalonId,long Version,string Level,bool Temporary,bool Valid);
    public static void Map(RouteGroupBuilder admin, NpgsqlDataSource db, PasswordHasher<string> hasher)
    {
        admin.AddEndpointFilter(async (ctx, next) =>
        {
            var http = ctx.HttpContext;
            var scope = http.GetEndpoint()?.Metadata.GetMetadata<ScopeMeta>()?.Value;
            var slug = (string)http.Request.RouteValues["slug"]!;
            var id = http.User.FindFirstValue("salon_id");
            if (id is null || !long.TryParse(http.User.FindFirstValue("salon_version"), CultureInfo.InvariantCulture, out var version))
                return Results.StatusCode(403);
            await using var cmd = db.CreateCommand("""
                SELECT a.access_level,a.temporary_until IS NOT NULL,
                       (a.temporary_until IS NULL OR a.temporary_until>now())
                FROM public."BarberShop" b JOIN public.salon_admin a ON a.salon_id=b.id
                WHERE b.slug=$1 AND b.id=$2 AND b.platform_active AND a.account_enabled AND a.session_version=$3
                """);
            cmd.Parameters.AddWithValue(slug);
            cmd.Parameters.AddWithValue(id);
            cmd.Parameters.AddWithValue(version);
            Access access;
            await using (var r = await cmd.ExecuteReaderAsync(http.RequestAborted))
            {
                if (!await r.ReadAsync(http.RequestAborted)) return Results.StatusCode(403);
                access = new(id, version, r.GetString(0), r.GetBoolean(1), r.GetBoolean(2));
            }
            if (!access.Valid) return Results.StatusCode(403);
            http.Items[AccessKey] = access;
            if (scope is Scope.Session or Scope.ChangePassword or Scope.Logout) return await next(ctx);
            if (access.Temporary) return Results.StatusCode(403);
            if (scope == Scope.ReadAgenda || access.Level == "full") return await next(ctx);
            return Results.StatusCode(403);
        });
        admin.MapGet("/access", (HttpContext ctx) =>
        {
            var access = (Access)ctx.Items[AccessKey]!;
            return Results.Ok(new { accessLevel = access.Level, mustChangePassword = access.Temporary });
        }).WithMetadata(new ScopeMeta(Scope.Session));
        admin.MapPost("/logout", async (HttpContext ctx) =>
        {
            await ctx.SignOutAsync();
            return Results.NoContent();
        }).WithMetadata(new ScopeMeta(Scope.Logout));
        admin.MapPost("/change-temporary-password", async (string slug, ChangePassword input, HttpContext ctx) =>
        {
            var access = (Access)ctx.Items[AccessKey]!;
            if (!access.Temporary) return Results.StatusCode(403);
            if (!PlatformOwner.ValidPassword(input.Password) || input.TemporaryPassword is not { Length: > 0 and <= 128 } ||
                input.Password == input.TemporaryPassword) return Results.BadRequest();
            await using var read = db.CreateCommand("""
                SELECT password_hash FROM public.salon_admin WHERE salon_id=$1 AND session_version=$2 AND temporary_until>now()
                """);
            read.Parameters.AddWithValue(access.SalonId);
            read.Parameters.AddWithValue(access.Version);
            if (await read.ExecuteScalarAsync(ctx.RequestAborted) is not string hash ||
                hasher.VerifyHashedPassword(slug, hash, input.TemporaryPassword) == PasswordVerificationResult.Failed)
                return Results.BadRequest();
            await using var cmd = db.CreateCommand("""
                UPDATE public.salon_admin a SET password_hash=$2, temporary_until=NULL, session_version=a.session_version+1
                FROM public."BarberShop" b WHERE b.id=a.salon_id AND a.salon_id=$1 AND a.session_version=$3
                  AND a.temporary_until>now() AND b.platform_active AND a.account_enabled
                """);
            cmd.Parameters.AddWithValue(access.SalonId);
            cmd.Parameters.AddWithValue(hasher.HashPassword(slug, input.Password!));
            cmd.Parameters.AddWithValue(access.Version);
            if (await cmd.ExecuteNonQueryAsync(ctx.RequestAborted) != 1) return Results.Conflict();
            await ctx.SignOutAsync();
            return Results.NoContent();
        }).WithMetadata(new ScopeMeta(Scope.ChangePassword)).RequireRateLimiting("login");
        admin.MapGet("/read-only-agenda", async (DateOnly day,HttpContext ctx) =>
        {
            var access = (Access)ctx.Items[AccessKey]!;
            if (day.Year is < 2000 or > 2100) return Results.BadRequest();
            await using var cmd = db.CreateCommand("""
                SELECT to_char(starts_at,'HH24:MI'), customer, service_name, outcome
                FROM public.booking WHERE salon_id=$1 AND starts_at >= $2::date AND starts_at < $2::date + 1
                  AND canceled_at IS NULL ORDER BY starts_at,id
                """);
            cmd.Parameters.AddWithValue(access.SalonId);
            cmd.Parameters.AddWithValue(day);
            await using var r = await cmd.ExecuteReaderAsync(ctx.RequestAborted);
            var rows = new List<object>();
            while (await r.ReadAsync(ctx.RequestAborted))
                rows.Add(new { time=r.GetString(0), customer=r.GetString(1), service=r.GetString(2), status=r.GetString(3) });
            return Results.Ok(rows);
        }).WithMetadata(new ScopeMeta(Scope.ReadAgenda));
    }
    sealed record ScopeMeta(Scope Value);
}
record ChangePassword(string? TemporaryPassword,string? Password);
