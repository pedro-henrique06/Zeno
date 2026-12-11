using Zeno.Domain.Enum;

namespace Zeno.Domain.Entry;

public class Entry
{
    public Guid Id { get; set; }

    public Guid UserId { get; set; }

    public string Title { get; set; } = string.Empty;

    public decimal Value { get; set; }

    public EntryKind Kind { get; set; }

    public string Description { get; set; } = string.Empty;

    public Guid? TagId { get; set; }

    public DateTime Date { get; set; } = DateTime.UtcNow;

    public bool IsRecurring { get; set; }

    public DateTime? RecurrenceEndDate { get; set; }

    public Guid? HouseId { get; set; }

    /// <summary>Card this entry was captured from via Apple Pay, if any; lets a card's kind be reapplied.</summary>
    public Guid? CaptureCardId { get; set; }

    /// <summary>Id do item na origem quando o lançamento foi importado de um banco (ex.: "tx:..." ou "bill:...").</summary>
    public string? ExternalId { get; set; }

    public Entry() { }
}
