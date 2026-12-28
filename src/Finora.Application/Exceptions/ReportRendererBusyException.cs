namespace Finora.Application.Exceptions;

/// <summary>O gerador de PDFs está ocupado e a espera pela vez excedeu o limite do pedido.</summary>
public class ReportRendererBusyException : Exception
{
    public ReportRendererBusyException()
        : base("Há outros relatórios a ser gerados. Tente novamente dentro de momentos.")
    {
    }
}
