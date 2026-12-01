using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Npgsql;

static class CustomerAccounts
{
    const string Scheme = "StudioBookCustomer";
    const string Policy = "StudioBookCustomerAccount";
    static readonly PasswordHasher<string> Hasher = new();
    static readonly string DummyHash = Hasher.HashPassword("dummy", Convert.ToHexString(RandomNumberGenerator.GetBytes(32)));
    static readonly Regex UsernamePattern = new("^[a-z0-9][a-z0-9_.-]{2,39}$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    static string? Username(string? value)
    {
        var normalized = value is { Length: <= 60 } ? value.Trim().ToLowerInvariant() : null;
        return normalized is not null && UsernamePattern.IsMatch(normalized) ? normalized : null;
    }
    static bool Password(string? input) => input is { Length: >= 12 and <= 128 } && !string.IsNullOrWhiteSpace(input);
    public static Guid? Id(ClaimsPrincipal? user) =>
        Guid.TryParse(user?.FindFirstValue("customer_account"),out var id) ? id : null;
    public static async Task<Guid?> OptionalId(HttpContext ctx) =>
        Id((await ctx.AuthenticateAsync(Scheme)).Principal);
    public static void Configure(WebApplicationBuilder builder,NpgsqlDataSource db)
    {
        builder.Services.AddAuthentication().AddCookie(Scheme,o =>
        {
            o.Cookie.Name = "studiobook.customer";
            o.Cookie.Path = "/api/salons";
            o.Cookie.HttpOnly = true;
            o.Cookie.SameSite = SameSiteMode.Strict;
            o.Cookie.SecurePolicy = builder.Environment.IsDevelopment() ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
            o.ExpireTimeSpan = TimeSpan.FromDays(7);
            o.SlidingExpiration = false;
            o.Events.OnRedirectToLogin = ctx => { ctx.Response.StatusCode = 401; return Task.CompletedTask; };
            o.Events.OnRedirectToAccessDenied = ctx => { ctx.Response.StatusCode = 403; return Task.CompletedTask; };
            o.Events.OnValidatePrincipal = async ctx =>
            {
                if (Id(ctx.Principal) is not Guid id || !long.TryParse(ctx.Principal?.FindFirstValue("customer_session"),out var version))
                {
                    ctx.RejectPrincipal(); return;
                }
                await using var cmd = db.CreateCommand("SELECT session_version FROM public.customer_account WHERE id=$1");
                cmd.Parameters.AddWithValue(id);
                if (await cmd.ExecuteScalarAsync(ctx.HttpContext.RequestAborted) is not long current || current!=version) ctx.RejectPrincipal();
            };
        });
        builder.Services.AddAuthorizationBuilder().AddPolicy(Policy,p => { p.AddAuthenticationSchemes(Scheme); p.RequireAuthenticatedUser(); });
    }
    static async Task Login(HttpContext ctx,Guid id,string username,long version) =>
        await ctx.SignInAsync(Scheme,new ClaimsPrincipal(new ClaimsIdentity([
            new Claim("customer_account",id.ToString()),new Claim(ClaimTypes.Name,username),
            new Claim("customer_session",version.ToString(CultureInfo.InvariantCulture))
        ],Scheme)),new AuthenticationProperties { IsPersistent = true });
    static (string Key,byte[] Hash) Recovery()
    {
        var key = RandomNumberGenerator.GetBytes(32);
        return (Convert.ToHexStringLower(key),SHA256.HashData(key));
    }
    static byte[]? KeyHash(string? code)
    {
        if (code is not { Length:64 }) return null;
        try { return SHA256.HashData(Convert.FromHexString(code)); }
        catch (FormatException) { return null; }
    }
    public static void Map(WebApplication app,NpgsqlDataSource db)
    {
        var root = app.MapGroup("/api/salons/customer-account");
        root.MapPost("/register", async (CustomerCredentials input,HttpContext ctx) =>
        {
            if (Username(input.Username) is not string username || !Password(input.Password)) return Results.BadRequest();
            var id=Guid.NewGuid();
            var (recoveryKey,recoveryHash)=Recovery();
            await using var cmd=db.CreateCommand("""
                INSERT INTO public.customer_account(id,username,password_hash,recovery_hash) VALUES ($1,$2,$3,$4)
                ON CONFLICT(username) DO NOTHING
                """);
            cmd.Parameters.AddWithValue(id); cmd.Parameters.AddWithValue(username);
            cmd.Parameters.AddWithValue(Hasher.HashPassword(username,input.Password!)); cmd.Parameters.AddWithValue(recoveryHash);
            if (await cmd.ExecuteNonQueryAsync(ctx.RequestAborted)!=1) return Results.Conflict();
            await Login(ctx,id,username,0);
            return Results.Ok(new { username,recoveryKey });
        }).RequireRateLimiting("customer-auth");
        root.MapPost("/login", async (CustomerCredentials input,HttpContext ctx) =>
        {
            if (Username(input.Username) is not string username || input.Password is not { Length: >0 and <=128 }) return Results.Unauthorized();
            await using var cmd=db.CreateCommand("SELECT id,password_hash,session_version FROM public.customer_account WHERE username=$1");
            cmd.Parameters.AddWithValue(username);
            await using var r=await cmd.ExecuteReaderAsync(ctx.RequestAborted);
            var found=await r.ReadAsync(ctx.RequestAborted);
            var hash=found?r.GetString(1):DummyHash;
            if (Hasher.VerifyHashedPassword(username,hash,input.Password)==PasswordVerificationResult.Failed || !found) return Results.Unauthorized();
            await Login(ctx,r.GetGuid(0),username,r.GetInt64(2));
            return Results.NoContent();
        }).RequireRateLimiting("customer-auth");
        root.MapPost("/recover", async (CustomerRecovery input,HttpContext ctx) =>
        {
            if (Username(input.Username) is not string username || KeyHash(input.RecoveryKey) is not byte[] hash || !Password(input.Password)) return Results.BadRequest();
            var (recoveryKey,newHash)=Recovery();
            await using var cmd=db.CreateCommand("""
                UPDATE public.customer_account SET password_hash=$3,recovery_hash=$4,session_version=session_version+1
                WHERE username=$1 AND recovery_hash=$2
                """);
            cmd.Parameters.AddWithValue(username);cmd.Parameters.AddWithValue(hash);
            cmd.Parameters.AddWithValue(Hasher.HashPassword(username,input.Password!));cmd.Parameters.AddWithValue(newHash);
            if (await cmd.ExecuteNonQueryAsync(ctx.RequestAborted)!=1) return Results.Unauthorized();
            await ctx.SignOutAsync(Scheme);
            return Results.Ok(new { username,recoveryKey });
        }).RequireRateLimiting("customer-auth");
        root.MapPost("/logout",async (HttpContext ctx) => { await ctx.SignOutAsync(Scheme);return Results.NoContent(); });

        var secure=root.MapGroup("").RequireAuthorization(Policy);
        secure.MapGet("/session",(HttpContext ctx)=>Results.Ok(new { username=ctx.User.Identity?.Name }));
        secure.MapGet("/history",async (int? page,HttpContext ctx)=>
        {
            var current=page??1;
            if(current is <1 or >10000) return Results.BadRequest();
            await using var cmd=db.CreateCommand("""
                SELECT k.id,b.slug,b.nome,k.service_id,k.service_name,
                    to_char(k.starts_at,'YYYY-MM-DD'),to_char(k.starts_at,'HH24:MI'),
                    CASE WHEN k.canceled_at IS NOT NULL THEN 'cancelled'
                         WHEN k.starts_at<=timezone('America/Sao_Paulo',now()) THEN 'past' ELSE 'upcoming' END,
                    b.platform_active AND coalesce(s.active,false)
                FROM public.booking k JOIN public."BarberShop" b ON b.id=k.salon_id
                LEFT JOIN public."BarbershopService" s ON s.id=k.service_id AND s."barbershopId"=b.id
                WHERE k.customer_account_id=$1
                ORDER BY k.starts_at DESC,k.id DESC LIMIT 26 OFFSET $2
                """);
            cmd.Parameters.AddWithValue(Id(ctx.User)!.Value);cmd.Parameters.AddWithValue((current-1)*25);
            await using var r=await cmd.ExecuteReaderAsync(ctx.RequestAborted);
            var items=new List<object>();
            while(await r.ReadAsync(ctx.RequestAborted)) items.Add(new {
                id=r.GetGuid(0),slug=r.GetString(1),name=r.GetString(2),serviceId=r.IsDBNull(3)?null:r.GetString(3),service=r.GetString(4),
                day=r.GetString(5),time=r.GetString(6),status=r.GetString(7),canRepeat=r.GetBoolean(8)
            });
            return Results.Ok(new { items=items.Take(25), hasMore=items.Count>25 });
        });
        secure.MapPost("/claim",async (BookingCode input,HttpContext ctx)=>
        {
            if(KeyHash(input.Code) is not byte[] hash) return Results.NotFound();
            await using var cmd=db.CreateCommand("""
                UPDATE public.booking SET customer_account_id=$2
                WHERE manage_hash=$1 AND (customer_account_id IS NULL OR customer_account_id=$2)
                """);
            cmd.Parameters.AddWithValue(hash);cmd.Parameters.AddWithValue(Id(ctx.User)!.Value);
            return await cmd.ExecuteNonQueryAsync(ctx.RequestAborted)==1?Results.NoContent():Results.NotFound();
        }).RequireRateLimiting("customer");
        secure.MapGet("/favorites",async (HttpContext ctx)=>
        {
            await using var cmd=db.CreateCommand("""
                SELECT b.slug,b.nome,b.address,b.layout,b.platform_active
                FROM public.customer_favorite f JOIN public."BarberShop" b ON b.id=f.salon_id
                WHERE f.account_id=$1 ORDER BY f.created_at DESC,b.slug LIMIT 50
                """);
            cmd.Parameters.AddWithValue(Id(ctx.User)!.Value);
            await using var r=await cmd.ExecuteReaderAsync(ctx.RequestAborted);
            var items=new List<object>();
            while(await r.ReadAsync(ctx.RequestAborted)) items.Add(new { slug=r.GetString(0), name=r.GetString(1), address=r.GetString(2), layout=r.GetString(3), active=r.GetBoolean(4) });
            return Results.Ok(items);
        });
        secure.MapPost("/favorites",async (CustomerFavorite input,HttpContext ctx)=>
        {
            if(input.Slug is not { Length:>0 and <=64 } || input.Saved is not bool saved) return Results.BadRequest();
            var id=Id(ctx.User)!.Value;
            await using var conn=await db.OpenConnectionAsync(ctx.RequestAborted);
            await using var tx=await conn.BeginTransactionAsync(ctx.RequestAborted);
            await using(var lockAccount=new NpgsqlCommand("SELECT id FROM public.customer_account WHERE id=$1 FOR UPDATE",conn,tx))
            {
                lockAccount.Parameters.AddWithValue(id);
                if(await lockAccount.ExecuteScalarAsync(ctx.RequestAborted) is not Guid) return Results.Unauthorized();
            }
            await using var cmd=new NpgsqlCommand(saved? """
                INSERT INTO public.customer_favorite(account_id,salon_id)
                SELECT $1,b.id FROM public."BarberShop" b
                WHERE b.slug=$2 AND b.platform_active AND (SELECT count(*) FROM public.customer_favorite WHERE account_id=$1)<50
                ON CONFLICT DO NOTHING
                """ : """
                DELETE FROM public.customer_favorite f USING public."BarberShop" b
                WHERE f.account_id=$1 AND f.salon_id=b.id AND b.slug=$2
                """,conn,tx);
            cmd.Parameters.AddWithValue(id);cmd.Parameters.AddWithValue(input.Slug);
            var count=await cmd.ExecuteNonQueryAsync(ctx.RequestAborted);
            if(saved && count==0)
            {
                await using var exists=new NpgsqlCommand("""
                    SELECT EXISTS(SELECT FROM public.customer_favorite f JOIN public."BarberShop" b ON b.id=f.salon_id
                      WHERE f.account_id=$1 AND b.slug=$2)
                    """,conn,tx);
                exists.Parameters.AddWithValue(id);exists.Parameters.AddWithValue(input.Slug);
                if(await exists.ExecuteScalarAsync(ctx.RequestAborted) is not true) return Results.Conflict();
            }
            await tx.CommitAsync(ctx.RequestAborted);
            return Results.NoContent();
        });
        secure.MapPost("/delete",async (CustomerDelete input,HttpContext ctx)=>
        {
            if (input.Password is not { Length:>0 and <=128 }) return Results.BadRequest();
            var id=Id(ctx.User)!.Value;
            await using var read=db.CreateCommand("SELECT username,password_hash,session_version FROM public.customer_account WHERE id=$1");
            read.Parameters.AddWithValue(id);
            await using var r=await read.ExecuteReaderAsync(ctx.RequestAborted);
            if(!await r.ReadAsync(ctx.RequestAborted) || Hasher.VerifyHashedPassword(r.GetString(0),r.GetString(1),input.Password)==PasswordVerificationResult.Failed)
                return Results.BadRequest();
            var version=r.GetInt64(2);
            await r.DisposeAsync();
            await using var cmd=db.CreateCommand("DELETE FROM public.customer_account WHERE id=$1 AND session_version=$2");
            cmd.Parameters.AddWithValue(id);cmd.Parameters.AddWithValue(version);
            if(await cmd.ExecuteNonQueryAsync(ctx.RequestAborted)!=1) return Results.Conflict();
            await ctx.SignOutAsync(Scheme);
            return Results.NoContent();
        }).RequireRateLimiting("customer-auth");
        Calendar.MapAccount(secure,db);
    }
}
record CustomerCredentials(string? Username,string? Password);
record CustomerRecovery(string? Username,string? RecoveryKey,string? Password);
record CustomerFavorite(string? Slug,bool? Saved);
record CustomerDelete(string? Password);
