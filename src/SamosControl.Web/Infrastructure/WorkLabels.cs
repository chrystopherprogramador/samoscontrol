using SamosControl.Domain;

namespace SamosControl.Web.Infrastructure;

public static class WorkLabels
{
    public static string Implementation(ImplementationStatus status) => status switch
    {
        ImplementationStatus.AguardandoInicio => "Aguardando início",
        ImplementationStatus.EmAndamento => "Em andamento",
        ImplementationStatus.AguardandoCliente => "Aguardando cliente",
        ImplementationStatus.AguardandoTerceiros => "Aguardando terceiros",
        ImplementationStatus.BloqueadaInternamente => "Bloqueada internamente",
        ImplementationStatus.EmHomologacao => "Em homologação",
        ImplementationStatus.ProntaParaGoLive => "Pronta para go-live",
        ImplementationStatus.EmProducao => "Em produção",
        ImplementationStatus.OperacaoAssistida => "Operação assistida",
        ImplementationStatus.Concluida => "Concluída",
        _ => status.ToString()
    };
    public static string Contract(ContractStatus status) => status switch
    {
        ContractStatus.AguardandoAssinatura => "Aguardando assinatura",
        ContractStatus.Substituido => "Substituído",
        _ => status.ToString()
    };
}
