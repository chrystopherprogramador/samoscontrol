using System.ComponentModel.DataAnnotations;

namespace SamosControl.Domain;

public enum PayableStatus { Pendente, EmProcessamento, Paga, Erro, Cancelada }

/// <summary>Conta a pagar lançada manualmente. Pagamento manual (comprovante) ou Pix via Efí após autorização.</summary>
public class Payable : BaseEntity
{
    [MaxLength(200)] public string Description { get; set; } = "";
    [MaxLength(200)] public string? Payee { get; set; }
    [MaxLength(60)] public string? Category { get; set; }
    public decimal Amount { get; set; }
    public DateTime DueDate { get; set; }
    public PayableStatus Status { get; set; } = PayableStatus.Pendente;
    [MaxLength(20)] public string? PixKeyType { get; set; }
    [MaxLength(200)] public string? PixKey { get; set; }
    /// <summary>Linha digitável / código de barras (informativo; boleto é pago fora do sistema).</summary>
    [MaxLength(120)] public string? BarCode { get; set; }
    [MaxLength(1000)] public string? Notes { get; set; }
    /// <summary>Idempotency id sent to the bank (Efí idEnvio).</summary>
    [MaxLength(40)] public string? PayoutId { get; set; }
    [MaxLength(60)] public string? PayoutReference { get; set; }
    public int Attempts { get; set; }
    public DateTime? PaidAt { get; set; }
    public decimal? PaidAmount { get; set; }
    [MaxLength(500)] public string? Error { get; set; }
    public DateTime? AuthorizedAt { get; set; }
    public int? AuthorizedByUserId { get; set; }
    public int? CreatedByUserId { get; set; }
}
