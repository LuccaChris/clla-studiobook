using System.Net.Mail;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Npgsql;

static class PlatformOwner
{
    const string Scheme = "StudioBookPlatform";
    const string Policy = "StudioBookPlatformOwner";
    static readonly PasswordHasher<string> Hasher = new();
    static readonly Regex SlugPattern = new("^[a-z0-9]+(-[a-z0-9]+)*$");
    static readonly HashSet<string> Reserved = ["directory", "customer-bookings"];
    static string? Clean(string? value, int max)
    {
        var trimmed = value?.Trim();
        return trimmed is { Length: > 0 } && trimmed.Length <= max ? trimmed : null;
    }
    internal static string? Email(string? value)
    {
        var email = Clean(value, 254)?.ToLowerInvariant();
        return MailAddress.TryCreate(email, out var parsed) && parsed.Address == email ? email : null;
    }
    internal static bool ValidPassword(string? password) => password is { Length: >= 16 and <= 128 } && !string.IsNullOrWhiteSpace(password);
    internal static bool ValidLevel(string? level) => level is "full" or "agenda_read";

    public static void Configure(WebApplicationBuilder builder)
    {
        var email = Email(builder.Configuration["PlatformOwner:Email"]);
        var hash = builder.Configuration["PlatformOwner:PasswordHash"];
        var stamp = email is null || string.IsNullOrEmpty(hash) ? null :
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(email + "\n" + hash)));
        builder.Services.AddSingleton(new OwnerCredential(email, hash, stamp));
        builder.Services.AddAuthentication().AddCookie(Scheme, o =>
        {
            o.Cookie.Name = "studiobook.platform";
            o.Cookie.Path = "/api/platform";
            o.Cookie.HttpOnly = true;
            o.Cookie.SameSite = SameSiteMode.Strict;
            o.Cookie.SecurePolicy = builder.Environment.IsDevelopment() ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
            o.ExpireTimeSpan = TimeSpan.FromHours(1);
            o.SlidingExpiration = false;
            o.Events.OnRedirectToLogin = ctx => { ctx.Response.StatusCode = 401; return Task.CompletedTask; };
            o.Events.OnRedirectToAccessDenied = ctx => { ctx.Response.StatusCode = 403; return Task.CompletedTask; };
            o.Events.OnValidatePrincipal = ctx =>
            {
                if (stamp is null || ctx.Principal?.FindFirstValue("platform_stamp") != stamp) ctx.RejectPrincipal();
                return Task.CompletedTask;
            };
        });
        builder.Services.AddAuthorizationBuilder().AddPolicy(Policy, p =>
        {
            p.AddAuthenticationSchemes(Scheme);
            p.RequireAuthenticatedUser();
        });
    }

    public static void PrintHash()
    {
        var password = Environment.GetEnvironmentVariable("STUDIOBOOK_PLATFORM_PASSWORD");
        if (!ValidPassword(password)) throw new ArgumentException("Defina STUDIOBOOK_PLATFORM_PASSWORD (16–128 caracteres) em ambiente seguro.");
        Console.WriteLine(Hasher.HashPassword("platform", password!));
    }

    public static void Map(WebApplication app, NpgsqlDataSource db)
    {
        var root = app.MapGroup("/api/platform");
        root.MapPost("/login", async (Login input, HttpContext ctx, OwnerCredential owner) =>
        {
            if (owner.Stamp is null) return Results.NotFound();
            if (Email(input.Email) != owner.Email || input.Password is not { Length: > 0 and <= 128 } ||
                Hasher.VerifyHashedPassword("platform", owner.Hash!, input.Password) == PasswordVerificationResult.Failed)
                return Results.Unauthorized();
            var identity = new ClaimsIdentity([new Claim("platform_stamp", owner.Stamp)], Scheme);
            await ctx.SignInAsync(Scheme, new ClaimsPrincipal(identity));
            return Results.NoContent();
        }).RequireRateLimiting("platform-login");
        var secure = root.MapGroup("").RequireAuthorization(Policy);
        secure.MapPost("/logout", async (HttpContext ctx) =>
        {
            await ctx.SignOutAsync(Scheme);
            return Results.NoContent();
        });
        secure.MapGet("/studios", async (HttpContext ctx) =>
        {
            await using var cmd = db.CreateCommand("""
                SELECT b.slug,b.nome,b.platform_client_name,b.platform_active,b.directory_phone,a.email,a.access_level,
                       a.temporary_until IS NOT NULL, coalesce(a.account_enabled,false)
                FROM public."BarberShop" b LEFT JOIN public.salon_admin a ON a.salon_id=b.id
                ORDER BY b.nome,b.slug
                """);
            await using var r = await cmd.ExecuteReaderAsync(ctx.RequestAborted);
            var list = new List<object>();
            while (await r.ReadAsync(ctx.RequestAborted)) list.Add(new
            {
                slug = r.GetString(0), name = r.GetString(1), clientName = r.GetString(2), active = r.GetBoolean(3),
                phone = r.IsDBNull(4) ? null : r.GetString(4), email = r.IsDBNull(5) ? null : r.GetString(5),
                accessLevel = r.IsDBNull(6) ? null : r.GetString(6), temporary = r.GetBoolean(7), accountEnabled = r.GetBoolean(8)
            });
            return Results.Ok(list);
        });
        secure.MapPost("/studios", async (StudioInput input, HttpContext ctx) =>
        {
            var slug = Clean(input.Slug, 64)?.ToLowerInvariant();
            var name = Clean(input.Name, 100);
            var address = Clean(input.Address, 200);
            var client = Clean(input.ClientName, 120);
            var phone = input.Phone is { Length: <= 40 } ? AdminSettings.NormalizePhone(input.Phone) : null;
            if (slug is null || !SlugPattern.IsMatch(slug) || Reserved.Contains(slug) || name is null ||
                address is null || client is null || phone is null ||
                input.Layout is not ("salon" or "barbershop" or "clinic" or "nutrition"))
                return Results.BadRequest();
            await using var cmd = db.CreateCommand("""
                INSERT INTO public."BarberShop"
                    (id,slug,nome,address,description,"imageUrl",phones,directory_phone,layout,platform_client_name,platform_active)
                VALUES ($1,$2,$3,$4,'','/banner.png',ARRAY[$5]::text[],$5,$6,$7,$8)
                """);
            foreach (var value in new object[] { Guid.NewGuid().ToString("N"), slug, name, address, phone, input.Layout, client, input.Active ?? false })
                cmd.Parameters.AddWithValue(value);
            try { await cmd.ExecuteNonQueryAsync(ctx.RequestAborted); }
            catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation) { return Results.Conflict(); }
            return Results.Created("/api/platform/studios", new { slug });
        });
        secure.MapPost("/studios/{slug}/status", (string slug, StudioStatus input, HttpContext ctx) =>
            input.Active is not bool active ? Task.FromResult<IResult>(Results.BadRequest()) : Update(db, """
                WITH studio AS (UPDATE public."BarberShop" SET platform_active=$2 WHERE slug=$1 RETURNING id),
                revoked AS (UPDATE public.salon_admin a SET session_version=a.session_version+1
                            FROM studio WHERE a.salon_id=studio.id AND NOT $2)
                SELECT id FROM studio
                """, ctx, slug, active, true));
        secure.MapPost("/studios/{slug}/client", async (string slug, StudioClient input, HttpContext ctx) =>
        {
            if (Clean(input.ClientName, 120) is not string client) return Results.BadRequest();
            return await Update(db, """UPDATE public."BarberShop" SET platform_client_name=$2 WHERE slug=$1""", ctx, slug, client);
        });
        secure.MapPost("/studios/{slug}/permissions", async (string slug, StudioPermissions input, HttpContext ctx) =>
        {
            if (!ValidLevel(input.AccessLevel)) return Results.BadRequest();
            return await Update(db, """
                UPDATE public.salon_admin a SET access_level=$2
                FROM public."BarberShop" b WHERE b.slug=$1 AND a.salon_id=b.id
                """, ctx, slug, input.AccessLevel!);
        });
        secure.MapPost("/studios/{slug}/account-status", (string slug, StudioStatus input, HttpContext ctx) =>
            input.Active is not bool active ? Task.FromResult<IResult>(Results.BadRequest()) : Update(db, """
                UPDATE public.salon_admin a SET account_enabled=$2,
                    session_version=CASE WHEN $2 THEN a.session_version ELSE a.session_version+1 END
                FROM public."BarberShop" b WHERE b.slug=$1 AND a.salon_id=b.id
                """, ctx, slug, active));
        secure.MapPost("/studios/{slug}/credentials", async (string slug, StudioCredentials input, HttpContext ctx) =>
        {
            if (Email(input.Email) is not string email || !ValidLevel(input.AccessLevel)) return Results.BadRequest();
            var password = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(20));
            await using var cmd = db.CreateCommand("""
                INSERT INTO public.salon_admin (salon_id,email,password_hash,access_level,temporary_until)
                SELECT id,$2,$3,$4,now()+interval '48 hours' FROM public."BarberShop" WHERE slug=$1
                ON CONFLICT (salon_id) DO UPDATE SET email=excluded.email,password_hash=excluded.password_hash,
                    access_level=excluded.access_level,temporary_until=excluded.temporary_until,
                    session_version=salon_admin.session_version+1
                """);
            cmd.Parameters.AddWithValue(slug);
            cmd.Parameters.AddWithValue(email);
            cmd.Parameters.AddWithValue(Hasher.HashPassword(slug,password));
            cmd.Parameters.AddWithValue(input.AccessLevel!);
            if (await cmd.ExecuteNonQueryAsync(ctx.RequestAborted) != 1) return Results.NotFound();
            return Results.Ok(new { email, password, expiresInHours = 48 });
        });
    }

    static async Task<IResult> Update(NpgsqlDataSource db, string sql, HttpContext ctx, string slug, object value, bool returnsId = false)
    {
        await using var cmd = db.CreateCommand(sql);
        cmd.Parameters.AddWithValue(slug);
        cmd.Parameters.AddWithValue(value);
        var found = returnsId ? await cmd.ExecuteScalarAsync(ctx.RequestAborted) is string : await cmd.ExecuteNonQueryAsync(ctx.RequestAborted) == 1;
        return found ? Results.NoContent() : Results.NotFound();
    }

    sealed record OwnerCredential(string? Email, string? Hash, string? Stamp);
}
record StudioInput(string? Slug,string? Name,string? Address,string? Phone,string? Layout,string? ClientName,bool? Active);
record StudioStatus(bool? Active);
record StudioClient(string? ClientName);
record StudioPermissions(string? AccessLevel);
record StudioCredentials(string? Email,string? AccessLevel);
