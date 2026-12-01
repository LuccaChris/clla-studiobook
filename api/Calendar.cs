using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using Npgsql;

static class Calendar
{
    // The requested dates change between endpoints. The slot rules stay shared.
    const string Day = "SELECT $3::date AS day";
    const string Period = """
        SELECT date::date AS day
        FROM generate_series($3::date, $4::date, interval '1 day') AS dates(date)
        """;
    const string SlotRules = """
        SELECT d.day, tick
        FROM requested_days d
        JOIN "BarberShop" b ON b.slug=$1 AND b.platform_active
        JOIN "BarbershopService" s ON s."barbershopId"=b.id AND s.id=$2 AND s.active
        LEFT JOIN salon_day_hours h ON h.salon_id=b.id AND h.day=d.day
        CROSS JOIN LATERAL generate_series(d.day+COALESCE(h.opens,b.opens),
            d.day+COALESCE(h.closes,b.closes)-s.minutes*interval '1 minute',interval '15 minutes') tick
        WHERE (h.day IS NOT NULL OR extract(isodow FROM d.day)::int=ANY(b.workdays))
          AND d.day BETWEEN timezone('America/Sao_Paulo',now())::date
                        AND timezone('America/Sao_Paulo',now())::date+90
          AND tick > timezone('America/Sao_Paulo',clock_timestamp()) + b.lead_minutes*interval '1 minute'
          AND NOT EXISTS (SELECT FROM salon_blocked_day d0 WHERE d0.salon_id=b.id AND d0.day=d.day)
          AND (h.day IS NOT NULL OR b.break_start IS NULL OR tick + s.minutes*interval '1 minute' <= d.day+b.break_start
                                   OR tick >= d.day+b.break_end)
          AND NOT EXISTS (SELECT FROM salon_time_block x WHERE x.salon_id=b.id AND x.day=d.day
              AND tick < d.day+x.ends AND tick+s.minutes*interval '1 minute' > d.day+x.starts)
          AND NOT EXISTS (SELECT FROM booking k WHERE k.salon_id=b.id AND k.canceled_at IS NULL AND k.outcome<>'no_show'
              AND k.starts_at < tick+s.minutes*interval '1 minute'+b.buffer_minutes*interval '1 minute'
              AND k.ends_at+b.buffer_minutes*interval '1 minute' > tick)
        """;
    // The owner can move any of their future bookings, including legacy rows without a service ID.
    internal static readonly string OwnerRescheduleAvailability = "WITH requested_days AS (" + Day + ") " +
        SlotRules.Replace(" + b.lead_minutes*interval '1 minute'", "", StringComparison.Ordinal)
            .Replace("""JOIN "BarbershopService" s ON s."barbershopId"=b.id AND s.id=$2 AND s.active""",
                "JOIN booking original ON original.id=$4 AND original.salon_id=b.id AND b.id=$2 AND original.canceled_at IS NULL AND original.outcome='scheduled' AND original.starts_at>timezone('America/Sao_Paulo',clock_timestamp())", StringComparison.Ordinal)
            .Replace("s.minutes*interval '1 minute'","(original.ends_at-original.starts_at)",StringComparison.Ordinal)
            .Replace("k.canceled_at IS NULL", "k.canceled_at IS NULL AND k.id<>$4", StringComparison.Ordinal);
    // Private rescheduling excludes only the already verified booking, not any other reservation.
    internal static readonly string RescheduleAvailability = "WITH requested_days AS (" + Day + ") " +
        SlotRules.Replace("AND s.active", "JOIN booking original ON original.id=$4 AND original.salon_id=b.id", StringComparison.Ordinal)
            .Replace("s.minutes*interval '1 minute'","(original.ends_at-original.starts_at)",StringComparison.Ordinal)
            .Replace("k.canceled_at IS NULL", "k.canceled_at IS NULL AND k.id<>$4", StringComparison.Ordinal);
    internal const string DailyAvailability = "WITH requested_days AS (" + Day + ") " + SlotRules;
    internal static readonly string OwnerDailyAvailability = DailyAvailability.Replace(" + b.lead_minutes*interval '1 minute'", "", StringComparison.Ordinal);
    const string PeriodAvailability = "WITH requested_days AS (" + Period +
        "), available AS (" + SlotRules + ") SELECT DISTINCT day FROM available ORDER BY day";


    public static void Map(RouteGroupBuilder salon, NpgsqlDataSource db)
    {
        salon.MapGet("/slots", async (string slug,string serviceId,DateOnly day) =>
        {
            await using var cmd=db.CreateCommand(DailyAvailability + " ORDER BY tick");
            AddSelection(cmd,slug,serviceId,day);
            await using var reader=await cmd.ExecuteReaderAsync();
            var slots=new List<string>();
            while(await reader.ReadAsync()) slots.Add(reader.GetDateTime(1).ToString("HH:mm",CultureInfo.InvariantCulture));
            return slots;
        });
        salon.MapGet("/availability", async (string slug, string serviceId, DateOnly start, DateOnly end) =>
        {
            if (end < start || end.DayNumber - start.DayNumber >= 31) return Results.BadRequest();

            await using var cmd = db.CreateCommand(PeriodAvailability);
            AddSelection(cmd, slug, serviceId, start);
            cmd.Parameters.AddWithValue(end);
            await using var reader = await cmd.ExecuteReaderAsync();
            var days = new List<DateOnly>();
            while (await reader.ReadAsync()) days.Add(reader.GetFieldValue<DateOnly>(0));
            return Results.Ok(days);
        });
        salon.MapPost("/bookings",async (string slug,Reservation input,HttpContext ctx) =>
        {
            if (string.IsNullOrWhiteSpace(input.Customer) || input.Customer.Length>100 ||
                string.IsNullOrWhiteSpace(input.ServiceId) ||
                !TimeOnly.TryParseExact(input.Time,"HH:mm",CultureInfo.InvariantCulture,DateTimeStyles.None,out var time))
                return Results.BadRequest();
            var phone=AdminSettings.NormalizePhone(input.Phone);
            if (!string.IsNullOrWhiteSpace(input.Phone) && phone is null) return Results.BadRequest();
            var accountId=await CustomerAccounts.OptionalId(ctx);
            await using var conn=await db.OpenConnectionAsync();
            await using var tx=await conn.BeginTransactionAsync(IsolationLevel.ReadCommitted);
            if (accountId is Guid account)
            {
                await using var verify=new NpgsqlCommand("SELECT id FROM public.customer_account WHERE id=$1 FOR KEY SHARE",conn,tx);
                verify.Parameters.AddWithValue(account);
                if (await verify.ExecuteScalarAsync(ctx.RequestAborted) is not Guid) accountId=null;
            }
            // Serialize check + insert for the same salon, also across API replicas.
            await using var gate=new NpgsqlCommand("""SELECT id FROM "BarberShop" WHERE slug=$1 AND platform_active FOR UPDATE""",conn,tx);
            gate.Parameters.AddWithValue(slug);
            if(await gate.ExecuteScalarAsync() is not string salonId) return Results.NotFound();
            // Compare with the quote the customer saw while the same salon lock also protects service edits.
            await using (var quote = new NpgsqlCommand("""
                SELECT "priceInCents",minutes FROM "BarbershopService"
                WHERE "barbershopId"=$1 AND id=$2 AND active
                FOR SHARE
                """,conn,tx))
            {
                quote.Parameters.AddWithValue(salonId);
                quote.Parameters.AddWithValue(input.ServiceId);
                await using var current=await quote.ExecuteReaderAsync();
                if (!await current.ReadAsync()) return Results.Conflict();
                var priceInCents=current.GetInt32(0);
                var minutes=current.GetInt32(1);
                if (input.ExpectedPriceInCents!=priceInCents || input.ExpectedMinutes!=minutes)
                    return Results.Conflict(new { code="service_changed", priceInCents, minutes });
            }
            var secret = RandomNumberGenerator.GetBytes(32);
            var id = Guid.NewGuid();
            await using var insert=new NpgsqlCommand("""
                INSERT INTO booking(id,salon_id,service_name,customer,starts_at,ends_at,service_id,price_in_cents,manage_hash,origin,customer_phone,customer_account_id)
                SELECT $4,$5,s.nome,$6,tick,tick+s.minutes*interval '1 minute',s.id,s."priceInCents",$8,'studiobook',$9,$10
                FROM (
                """ + DailyAvailability + """

                ) slots JOIN "BarbershopService" s ON s.id=$2 AND s.active
                WHERE tick=$7
                """,conn,tx);
            AddSelection(insert,slug,input.ServiceId,input.Day);
            insert.Parameters.AddWithValue(id);
            insert.Parameters.AddWithValue(salonId);
            insert.Parameters.AddWithValue(input.Customer.Trim());
            insert.Parameters.AddWithValue(input.Day.ToDateTime(time));
            insert.Parameters.AddWithValue(SHA256.HashData(secret));
            insert.Parameters.Add(AdminSettings.NullableParameter(NpgsqlTypes.NpgsqlDbType.Text,phone));
            insert.Parameters.Add(AdminSettings.NullableParameter(NpgsqlTypes.NpgsqlDbType.Uuid,accountId));
            if(await insert.ExecuteNonQueryAsync()!=1) return Results.Conflict();
            await tx.CommitAsync();
            return Results.Ok(new { time=input.Time, day=input.Day, manageCode=Convert.ToHexStringLower(secret), savedToAccount=accountId is not null });
        });
    }

    public static void MapCustomer(WebApplication app, NpgsqlDataSource db)
    {
        var customer = app.MapGroup("/api/salons/customer-bookings").RequireRateLimiting("customer");
        customer.MapPost("/details", (BookingCode input, HttpContext ctx) =>
            Details(db, BookingAccess.FromLink(input.Code), ctx.RequestAborted));
        customer.MapPost("/slots", (BookingDay input, HttpContext ctx) =>
            Available(db, BookingAccess.FromLink(input.Code), input.Day, ctx.RequestAborted));
        customer.MapPost("/cancel", (BookingRevision input, HttpContext ctx) =>
            ChangeBooking(db, BookingAccess.FromLink(input.Code), input.Revision, null, ctx.RequestAborted));
        customer.MapPost("/reschedule", (BookingMove input, HttpContext ctx) =>
            Move(db, BookingAccess.FromLink(input.Code),input.Revision,input.Day,input.Time,ctx.RequestAborted));
    }

    public static void MapAccount(RouteGroupBuilder root,NpgsqlDataSource db)
    {
        var group=root.MapGroup("/bookings/{id:guid}").RequireRateLimiting("customer");
        group.MapPost("/details",(Guid id,HttpContext ctx) =>
            Details(db,BookingAccess.FromAccount(id,CustomerAccounts.Id(ctx.User)!.Value),ctx.RequestAborted));
        group.MapPost("/slots",(Guid id,AccountBookingDay input,HttpContext ctx) =>
            Available(db,BookingAccess.FromAccount(id,CustomerAccounts.Id(ctx.User)!.Value),input.Day,ctx.RequestAborted));
        group.MapPost("/cancel",(Guid id,AccountBookingRevision input,HttpContext ctx) =>
            ChangeBooking(db,BookingAccess.FromAccount(id,CustomerAccounts.Id(ctx.User)!.Value),input.Revision,null,ctx.RequestAborted));
        group.MapPost("/reschedule",(Guid id,AccountBookingMove input,HttpContext ctx) =>
            Move(db,BookingAccess.FromAccount(id,CustomerAccounts.Id(ctx.User)!.Value),input.Revision,input.Day,input.Time,ctx.RequestAborted));
    }

    sealed record BookingAccess(byte[]? Hash,Guid Id,Guid Account)
    {
        public static BookingAccess? FromLink(string? code) => ManageHash(code) is byte[] hash ? new(hash,Guid.Empty,Guid.Empty) : null;
        public static BookingAccess FromAccount(Guid id,Guid account) => new(null,id,account);
        public string Where(string prefix="") => Hash is not null ? prefix+"manage_hash=$1" : prefix+"id=$1 AND "+prefix+"customer_account_id=$2";
        public void Bind(NpgsqlCommand cmd)
        {
            if (Hash is not null) cmd.Parameters.AddWithValue(Hash);
            else { cmd.Parameters.AddWithValue(Id); cmd.Parameters.AddWithValue(Account); }
        }
    }

    static async Task<IResult> Details(NpgsqlDataSource db,BookingAccess? access,CancellationToken ct)
    {
        if (access is null) return Results.NotFound();
        var record=await ReadBooking(db,access,ct);
        return record is null ? Results.NotFound() : Results.Ok(record);
    }
    static async Task<IResult> Available(NpgsqlDataSource db,BookingAccess? access,DateOnly day,CancellationToken ct)
    {
        if (access is null) return Results.NotFound();
        var record=await ReadBooking(db,access,ct);
        if (record is null) return Results.NotFound();
        if (!record.CanChange) return Results.Conflict();
        if (day.Year is <2000 or >2100) return Results.BadRequest();
        await using var cmd=db.CreateCommand(RescheduleAvailability+" ORDER BY tick");
        AddSelection(cmd,record.Slug,record.ServiceId,day);
        cmd.Parameters.AddWithValue(record.Id);
        await using var reader=await cmd.ExecuteReaderAsync(ct);
        var slots=new List<string>();
        while (await reader.ReadAsync(ct)) slots.Add(reader.GetDateTime(1).ToString("HH:mm",CultureInfo.InvariantCulture));
        return Results.Ok(slots);
    }
    static Task<IResult> Move(NpgsqlDataSource db,BookingAccess? access,int? revision,DateOnly day,string? time,CancellationToken ct)
    {
        if (day.Year is <2000 or >2100 ||
            !TimeOnly.TryParseExact(time,"HH:mm",CultureInfo.InvariantCulture,DateTimeStyles.None,out var parsed))
            return Task.FromResult<IResult>(Results.BadRequest());
        return ChangeBooking(db,access,revision,day.ToDateTime(parsed),ct);
    }

    static byte[]? ManageHash(string? code)
    {
        if (code is null || code.Length != 64) return null;
        try { return SHA256.HashData(Convert.FromHexString(code)); }
        catch (FormatException) { return null; }
    }

    const string ReadSql = """
        SELECT k.id,b.slug,b.nome,b.address,k.service_id,k.service_name,k.price_in_cents,k.starts_at,
               extract(epoch FROM k.ends_at-k.starts_at)::int/60,
               k.canceled_at IS NOT NULL, k.starts_at <= timezone('America/Sao_Paulo',clock_timestamp()),
               b.platform_active AND k.starts_at > timezone('America/Sao_Paulo',clock_timestamp()) + b.cutoff_hours * interval '1 hour',k.revision,b.cutoff_hours
        FROM booking k JOIN "BarberShop" b ON b.id=k.salon_id WHERE 
        """;

    static async Task<CustomerBooking?> ReadBooking(NpgsqlDataSource db, BookingAccess access, CancellationToken ct)
    {
        await using var cmd = db.CreateCommand(ReadSql+" "+access.Where("k."));
        access.Bind(cmd);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct)) return null;
        var starts = r.GetDateTime(7);
        var status = r.GetBoolean(9) ? "cancelled" : r.GetBoolean(10) ? "past" : "upcoming";
        return new CustomerBooking(r.GetGuid(0),r.GetString(1),r.GetString(2),r.GetString(3),r.GetString(4),
            r.GetString(5),r.GetInt32(6),starts.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            starts.ToString("HH:mm", CultureInfo.InvariantCulture),r.GetInt32(8),status,
            status=="upcoming" && r.GetBoolean(11),r.GetInt32(13),r.GetInt32(12));
    }

    static async Task<IResult> ChangeBooking(NpgsqlDataSource db, BookingAccess? access, int? revision,
        DateTime? requested, CancellationToken ct)
    {
        if (access is null) return Results.NotFound();
        if (revision is null or < 0) return Results.BadRequest();
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        // Same gate as new bookings. Competing requests cannot claim a candidate slot mid-move.
        await using var gate = new NpgsqlCommand("""
            SELECT b.slug FROM "BarberShop" b JOIN booking k ON b.id=k.salon_id
            WHERE b.platform_active AND
            """+" "+access.Where("k.")+" FOR UPDATE OF b", conn, tx);
        access.Bind(gate);
        if (await gate.ExecuteScalarAsync(ct) is not string slug) return Results.NotFound();

        Guid id;
        string serviceId;
        DateTime previous;
        await using (var current = new NpgsqlCommand("""
            SELECT id,service_id,starts_at,
                   canceled_at IS NULL AND outcome='scheduled' AND starts_at > timezone('America/Sao_Paulo',clock_timestamp()) + (SELECT cutoff_hours FROM "BarberShop" WHERE id=booking.salon_id) * interval '1 hour'
                   ,revision
            FROM booking WHERE
            """+" "+access.Where()+" FOR UPDATE",conn,tx))
        {
            access.Bind(current);
            await using var r = await current.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct)) return Results.NotFound();
            (id, serviceId, previous) = (r.GetGuid(0),r.GetString(1),r.GetDateTime(2));
            if (!r.GetBoolean(3) || r.GetInt32(4) != revision) return Results.Conflict();
        }
        if (requested is DateTime start)
        {
            if (start == previous) return Results.Conflict();
            await using var change = new NpgsqlCommand("""
                UPDATE booking k SET starts_at=slots.tick,ends_at=slots.tick+(k.ends_at-k.starts_at),revision=k.revision+1
                FROM (
                """ + RescheduleAvailability + """
                ) slots JOIN "BarbershopService" s ON s.id=$2
                WHERE k.id=$4 AND k.canceled_at IS NULL AND slots.tick=$5
                """,conn,tx);
            AddSelection(change,slug,serviceId,DateOnly.FromDateTime(start));
            change.Parameters.AddWithValue(id);
            change.Parameters.AddWithValue(start);
            if (await change.ExecuteNonQueryAsync(ct) != 1) return Results.Conflict();
        }
        else
        {
            await using var cancel = new NpgsqlCommand("UPDATE booking SET canceled_at=now(),revision=revision+1 WHERE id=$1",conn,tx);
            cancel.Parameters.AddWithValue(id);
            if (await cancel.ExecuteNonQueryAsync(ct) != 1) return Results.Conflict();
        }
        await tx.CommitAsync(ct);
        return Results.NoContent();
    }

    internal static void AddSelection(NpgsqlCommand cmd,string slug,string serviceId,DateOnly day)
    {
        cmd.Parameters.AddWithValue(slug);
        cmd.Parameters.AddWithValue(serviceId);
        cmd.Parameters.AddWithValue(day);
    }
}
record Reservation(string Customer,string ServiceId,DateOnly Day,string Time,string? Phone,int? ExpectedPriceInCents,int? ExpectedMinutes);

record BookingCode(string? Code);
record BookingDay(string? Code, DateOnly Day);
record BookingRevision(string? Code, int? Revision);
record BookingMove(string? Code, int? Revision, DateOnly Day, string? Time);
record CustomerBooking(Guid Id, string Slug, string Name, string Address, string ServiceId, string Service,
    int PriceInCents, string Day, string Time, int Minutes, string Status, bool CanChange, int ChangeCutoffHours, int Revision);

record AccountBookingDay(DateOnly Day);
record AccountBookingRevision(int? Revision);
record AccountBookingMove(int? Revision,DateOnly Day,string? Time);
