using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ShaydreCrm.Api.Data;
using ShaydreCrm.Api.Models;
namespace ShaydreCrm.Api.Controllers;

// Follow-ups: what an RO did with a customer (calls, meetings ...), what was committed, and what is due next.
// An RO only sees his own customers; an Admin sees everything.
[ApiController, Authorize, Route("api/customer-followups")]
public class CustomerFollowUpsController(AppDbContext db) : ControllerBase
{
    // ---- who is calling? (same rules as CustomersController) ----
    bool IsAgent => User.IsInRole("Agent");
    int MyAgentId => int.TryParse(User.FindFirst("agentId")?.Value, out var id) ? id : -1;
    bool CanAccess(Customer c) => c.IsActive && (!IsAgent || c.AgentId == MyAgentId);

    // "today" is the Indian date, whatever the server's own time zone is
    static readonly TimeZoneInfo Ist = FindIst();
    static TimeZoneInfo FindIst()
    {
        foreach (var id in new[] { "India Standard Time", "Asia/Kolkata" })
            try { return TimeZoneInfo.FindSystemTimeZoneById(id); } catch { /* try the next name */ }
        return TimeZoneInfo.CreateCustomTimeZone("IST", TimeSpan.FromHours(5.5), "IST", "IST");
    }
    static DateTime IstNow() =>
        DateTime.SpecifyKind(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, Ist), DateTimeKind.Unspecified);

    static string? Clean(string? s) { s = s?.Trim(); return string.IsNullOrEmpty(s) ? null : s; }

    // one past follow-up, used to build the "last time" information of a customer
    private record Act(int CustomerId, DateTime FollowUpDate, FollowUpType Type, string Summary,
        string? CustomerResponse, string? Commitment, string? NextAction);

    // ---------------------------------------------------------------------------------------------
    // Everything done with ONE customer: summary, last meeting, last commitment and the full timeline
    // ---------------------------------------------------------------------------------------------
    [HttpGet("customer/{customerId:int}")]
    public async Task<IActionResult> Timeline(int customerId)
    {
        var c = await db.Customers.AsNoTracking().Include(x => x.Agent).FirstOrDefaultAsync(x => x.Id == customerId);
        if (c is null || !CanAccess(c)) return NotFound();

        var rows = await db.FollowUps.AsNoTracking()
            .Where(f => f.CustomerId == customerId)
            .OrderByDescending(f => f.FollowUpDate).ThenByDescending(f => f.Id)
            .Take(500)
            .Select(f => new
            {
                f.Id,
                f.FollowUpDate,
                f.Type,
                f.Summary,
                f.CustomerResponse,
                f.Commitment,
                f.StageAfter,
                f.NextAction,
                f.NextFollowUpDate,
                f.Remarks,
                f.CreatedBy,
                AgentName = f.Agent != null ? f.Agent.Name : null
            })
            .ToListAsync();

        var last = rows.FirstOrDefault();
        var lastMeeting = rows.FirstOrDefault(r => r.Type == FollowUpType.Meeting || r.Type == FollowUpType.SiteVisit);
        var lastCommit = rows.FirstOrDefault(r => !string.IsNullOrWhiteSpace(r.Commitment));

        return Ok(new
        {
            customer = new
            {
                c.Id,
                c.CustomerCode,
                c.CompanyName,
                c.ContactPerson,
                c.Mobile,
                c.Email,
                c.District,
                Stage = c.Stage.ToString(),
                StageId = (int)c.Stage,
                c.IsLost,
                c.NextFollowUpDate,
                c.LastContactedAt,
                AgentName = c.Agent != null ? c.Agent.Name : null
            },
            stats = new
            {
                total = rows.Count,
                calls = rows.Count(r => r.Type is FollowUpType.Call or FollowUpType.WhatsApp or FollowUpType.Email),
                meetings = rows.Count(r => r.Type == FollowUpType.Meeting),
                siteVisits = rows.Count(r => r.Type == FollowUpType.SiteVisit),
                lastAt = last?.FollowUpDate,
                lastMeetingAt = lastMeeting?.FollowUpDate,
                lastMeetingType = lastMeeting?.Type.ToString()
            },
            last = last == null ? null : new
            {
                last.FollowUpDate,
                Type = last.Type.ToString(),
                last.Summary,
                last.CustomerResponse,
                last.Commitment,
                last.NextAction
            },
            lastCommitment = lastCommit == null ? null : new { Text = lastCommit.Commitment, At = lastCommit.FollowUpDate },
            items = rows.Select(r => new
            {
                r.Id,
                r.FollowUpDate,
                Type = r.Type.ToString(),
                r.Summary,
                r.CustomerResponse,
                r.Commitment,
                StageAfter = r.StageAfter.ToString(),
                r.NextAction,
                r.NextFollowUpDate,
                r.Remarks,
                r.CreatedBy,
                r.AgentName
            })
        });
    }

    // ---------------------------------------------------------------------------------------------
    // Log a follow-up. Also moves the customer: last contacted, next follow-up date and stage.
    // ---------------------------------------------------------------------------------------------
    [HttpPost]
    public async Task<IActionResult> Create(FollowUp d)
    {
        var summary = d.Summary?.Trim() ?? "";
        if (summary.Length == 0) return BadRequest(new { message = "Please write what was discussed (summary)." });
        if (!Enum.IsDefined(d.Type)) return BadRequest(new { message = "Choose a valid follow-up type." });

        var c = await db.Customers.FirstOrDefaultAsync(x => x.Id == d.CustomerId);
        if (c is null || !CanAccess(c)) return NotFound();

        var now = IstNow();
        var when = d.FollowUpDate == default ? now : d.FollowUpDate;
        if (when > now.AddMinutes(10))
            return BadRequest(new { message = "The follow-up time cannot be in the future. Use \"Next follow-up date\" to schedule the next one." });

        DateTime? next = d.NextFollowUpDate?.Date;
        if (next is DateTime nd && nd < when.Date)
            return BadRequest(new { message = "Next follow-up date cannot be before this follow-up." });

        var stage = d.StageAfter == 0 ? c.Stage : d.StageAfter;
        if (!Enum.IsDefined(stage)) return BadRequest(new { message = "Choose a valid stage." });

        var f = new FollowUp
        {
            CustomerId = c.Id,
            AgentId = IsAgent ? MyAgentId : c.AgentId,
            FollowUpDate = when,
            Type = d.Type,
            Summary = summary,
            CustomerResponse = Clean(d.CustomerResponse),
            Commitment = Clean(d.Commitment),
            StageAfter = stage,
            NextAction = Clean(d.NextAction),
            NextFollowUpDate = next,
            Remarks = Clean(d.Remarks),
            CreatedBy = User.Identity?.Name,
            CreatedAt = DateTime.UtcNow
        };
        db.FollowUps.Add(f);

        // Only the newest interaction moves the customer, so adding an older entry later does not
        // overwrite the current "next follow-up" date.
        bool isLatest = c.LastContactedAt == null || when >= c.LastContactedAt;
        if (isLatest)
        {
            c.LastContactedAt = when;
            c.NextFollowUpDate = next;
            if (!c.IsLost) c.Stage = stage;
        }

        var brief = summary.Length > 200 ? summary[..200] : summary;
        db.AuditLogs.Add(new AuditLog
        {
            UserName = User.Identity?.Name,
            Action = "FollowUp",
            Entity = "Customer",
            EntityId = c.Id,
            Details = $"{d.Type}: {brief}"
        });

        await db.SaveChangesAsync();
        return Ok(new { f.Id, nextFollowUpDate = c.NextFollowUpDate, stage = c.Stage.ToString() });
    }

    // ---------------------------------------------------------------------------------------------
    // For the RO dashboard.
    //   scope=due       follow-ups due today + overdue (default)
    //   scope=upcoming  the next 7 days
    //   scope=new       customers nobody has contacted yet
    // Every item carries what happened last time: last meeting, last commitment, next action.
    // ---------------------------------------------------------------------------------------------
    [HttpGet("due")]
    public async Task<IActionResult> Due([FromQuery] string scope = "due", [FromQuery] int? agentId = null)
    {
        var today = IstNow().Date;
        var tomorrow = today.AddDays(1);
        var weekEnd = today.AddDays(8);

        var q = db.Customers.AsNoTracking()
            .Where(c => c.IsActive && !c.IsLost && c.Stage < PipelineStage.Completed);
        if (IsAgent) { var me = MyAgentId; q = q.Where(c => c.AgentId == me); }
        else if (agentId.HasValue) q = q.Where(c => c.AgentId == agentId.Value);

        var counts = new
        {
            overdue = await q.CountAsync(c => c.NextFollowUpDate < today),
            dueToday = await q.CountAsync(c => c.NextFollowUpDate >= today && c.NextFollowUpDate < tomorrow),
            upcoming = await q.CountAsync(c => c.NextFollowUpDate >= tomorrow && c.NextFollowUpDate < weekEnd),
            notContacted = await q.CountAsync(c => c.LastContactedAt == null && c.NextFollowUpDate == null)
        };

        IQueryable<Customer> list = scope switch
        {
            "upcoming" => q.Where(c => c.NextFollowUpDate >= tomorrow && c.NextFollowUpDate < weekEnd).OrderBy(c => c.NextFollowUpDate),
            "new" => q.Where(c => c.LastContactedAt == null && c.NextFollowUpDate == null).OrderByDescending(c => c.Id),
            _ => q.Where(c => c.NextFollowUpDate < tomorrow).OrderBy(c => c.NextFollowUpDate)
        };

        var customers = await list.Take(200)
            .Select(c => new
            {
                c.Id,
                c.CustomerCode,
                c.CompanyName,
                c.ContactPerson,
                c.Mobile,
                c.Stage,
                c.NextFollowUpDate,
                c.LastContactedAt,
                c.EnquiryDate,
                c.District,
                AgentName = c.Agent != null ? c.Agent.Name : null
            })
            .ToListAsync();

        // the past follow-ups of these customers, newest first, grouped in memory
        var byCustomer = new Dictionary<int, List<Act>>();
        if (customers.Count > 0)
        {
            var ids = customers.Select(c => c.Id).ToList();
            var acts = await db.FollowUps.AsNoTracking()
                .Where(f => ids.Contains(f.CustomerId))
                .OrderByDescending(f => f.FollowUpDate).ThenByDescending(f => f.Id)
                .Select(f => new Act(f.CustomerId, f.FollowUpDate, f.Type, f.Summary, f.CustomerResponse, f.Commitment, f.NextAction))
                .Take(5000)
                .ToListAsync();
            byCustomer = acts.GroupBy(a => a.CustomerId).ToDictionary(g => g.Key, g => g.ToList());
        }

        var items = customers.Select(c =>
        {
            byCustomer.TryGetValue(c.Id, out var fs);
            fs ??= new List<Act>();
            var last = fs.FirstOrDefault();
            var meeting = fs.FirstOrDefault(a => a.Type == FollowUpType.Meeting || a.Type == FollowUpType.SiteVisit);
            var commit = fs.FirstOrDefault(a => !string.IsNullOrWhiteSpace(a.Commitment));
            int overdueDays = c.NextFollowUpDate is DateTime nd && nd.Date < today ? (today - nd.Date).Days : 0;

            return new
            {
                c.Id,
                c.CustomerCode,
                c.CompanyName,
                c.ContactPerson,
                c.Mobile,
                c.District,
                c.AgentName,
                Stage = c.Stage.ToString(),
                c.NextFollowUpDate,
                OverdueDays = overdueDays,
                c.LastContactedAt,
                c.EnquiryDate,
                TouchCount = fs.Count,
                LastMeetingAt = meeting?.FollowUpDate,
                LastMeetingType = meeting?.Type.ToString(),
                LastType = last?.Type.ToString(),
                LastSummary = last?.Summary,
                LastResponse = last?.CustomerResponse,
                LastNextAction = last?.NextAction,
                LastCommitment = commit?.Commitment,
                LastCommitmentAt = commit?.FollowUpDate
            };
        }).ToList();

        return Ok(new { counts, items });
    }

    // ---------------------------------------------------------------------------------------------
    // Activity across customers (paged): customerId / agentId / type / from / to filters
    // ---------------------------------------------------------------------------------------------
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] int? customerId, [FromQuery] int? agentId, [FromQuery] FollowUpType? type,
        [FromQuery] DateTime? from, [FromQuery] DateTime? to, [FromQuery] int page = 1, [FromQuery] int pageSize = 25)
    {
        page = Math.Max(page, 1);
        pageSize = Math.Clamp(pageSize, 5, 100);

        var q = db.FollowUps.AsNoTracking().Where(f => f.Customer!.IsActive);
        if (IsAgent) { var me = MyAgentId; q = q.Where(f => f.Customer!.AgentId == me); }
        else if (agentId.HasValue) q = q.Where(f => f.AgentId == agentId.Value);

        if (customerId.HasValue) q = q.Where(f => f.CustomerId == customerId.Value);
        if (type.HasValue) q = q.Where(f => f.Type == type.Value);
        if (from.HasValue) { var a = from.Value.Date; q = q.Where(f => f.FollowUpDate >= a); }
        if (to.HasValue) { var b = to.Value.Date.AddDays(1); q = q.Where(f => f.FollowUpDate < b); }

        var total = await q.CountAsync();
        var rows = await q.OrderByDescending(f => f.FollowUpDate).ThenByDescending(f => f.Id)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(f => new
            {
                f.Id,
                f.CustomerId,
                CompanyName = f.Customer!.CompanyName,
                f.FollowUpDate,
                f.Type,
                f.Summary,
                f.CustomerResponse,
                f.Commitment,
                f.NextAction,
                f.NextFollowUpDate,
                AgentName = f.Agent != null ? f.Agent.Name : null
            })
            .ToListAsync();

        var items = rows.Select(r => new
        {
            r.Id,
            r.CustomerId,
            r.CompanyName,
            r.FollowUpDate,
            Type = r.Type.ToString(),
            r.Summary,
            r.CustomerResponse,
            r.Commitment,
            r.NextAction,
            r.NextFollowUpDate,
            r.AgentName
        });
        return Ok(new { items, total, page, pageSize });
    }
    [HttpGet("agents-summary"), Authorize(Roles = "Admin")]
    public async Task<IActionResult> AgentsSummary([FromQuery] DateTime? from, [FromQuery] DateTime? to)
    {
        var today = IstNow().Date;
        var tomorrow = today.AddDays(1);
        var start = (from ?? today.AddDays(-29)).Date;
        var end = (to ?? today).Date.AddDays(1);                 // "to" is inclusive

        var agents = await db.Agents.AsNoTracking().Where(a => !a.IsDeleted)
            .Select(a => new { a.Id, a.AgentCode, a.Name, a.IsActive })
            .ToListAsync();

        // what each RO did in the period
        var done = (await db.FollowUps.AsNoTracking()
            .Where(f => f.AgentId != null && f.FollowUpDate >= start && f.FollowUpDate < end && f.Customer!.IsActive)
            .GroupBy(f => f.AgentId!.Value)
            .Select(g => new
            {
                AgentId = g.Key,
                Total = g.Count(),
                Calls = g.Count(f => f.Type == FollowUpType.Call || f.Type == FollowUpType.WhatsApp || f.Type == FollowUpType.Email),
                Meetings = g.Count(f => f.Type == FollowUpType.Meeting),
                Visits = g.Count(f => f.Type == FollowUpType.SiteVisit),
                Customers = g.Select(f => f.CustomerId).Distinct().Count(),
                Commitments = g.Count(f => f.Commitment != null && f.Commitment != "")
            })
            .ToListAsync()).ToDictionary(x => x.AgentId);

        // the latest activity of each RO, whatever the period
        var last = (await db.FollowUps.AsNoTracking()
            .Where(f => f.AgentId != null)
            .GroupBy(f => f.AgentId!.Value)
            .Select(g => new { AgentId = g.Key, At = g.Max(f => f.FollowUpDate) })
            .ToListAsync()).ToDictionary(x => x.AgentId, x => x.At);

        // what is pending on each RO's customers right now
        var pending = (await db.Customers.AsNoTracking()
            .Where(c => c.AgentId != null && !c.IsLost && c.Stage < PipelineStage.Completed)
            .GroupBy(c => c.AgentId!.Value)
            .Select(g => new
            {
                AgentId = g.Key,
                Active = g.Count(),
                Overdue = g.Count(c => c.NextFollowUpDate < today),
                DueToday = g.Count(c => c.NextFollowUpDate >= today && c.NextFollowUpDate < tomorrow),
                NotContacted = g.Count(c => c.LastContactedAt == null && c.NextFollowUpDate == null)
            })
            .ToListAsync()).ToDictionary(x => x.AgentId);

        var items = agents.Select(a =>
        {
            done.TryGetValue(a.Id, out var d);
            pending.TryGetValue(a.Id, out var p);
            DateTime? lastAt = last.TryGetValue(a.Id, out var l) ? l : null;
            return new
            {
                agentId = a.Id,
                a.AgentCode,
                a.Name,
                a.IsActive,
                activeCustomers = p?.Active ?? 0,
                followUps = d?.Total ?? 0,
                calls = d?.Calls ?? 0,
                meetings = d?.Meetings ?? 0,
                siteVisits = d?.Visits ?? 0,
                customersContacted = d?.Customers ?? 0,
                commitments = d?.Commitments ?? 0,
                overdue = p?.Overdue ?? 0,
                dueToday = p?.DueToday ?? 0,
                notContacted = p?.NotContacted ?? 0,
                lastActivityAt = lastAt
            };
        }).OrderByDescending(x => x.followUps).ThenBy(x => x.Name).ToList();

        return Ok(new
        {
            from = start,
            to = end.AddDays(-1),
            agents = items,
            totals = new
            {
                followUps = items.Sum(x => x.followUps),
                calls = items.Sum(x => x.calls),
                meetings = items.Sum(x => x.meetings),
                siteVisits = items.Sum(x => x.siteVisits),
                customersContacted = items.Sum(x => x.customersContacted),
                commitments = items.Sum(x => x.commitments),
                overdue = items.Sum(x => x.overdue),
                dueToday = items.Sum(x => x.dueToday)
            }
        });
    }
}