namespace Invoicing.Work;

public static class WorkServices
{
    public static void AddWorkServices(this IServiceCollection services)
    {
        services.AddSingleton<ClockService>();
        services.AddSingleton<InvoiceService>();
        services.AddSingleton<CustomerService>();
        services.AddSingleton<ReportService>();
        services.AddSingleton<AdminService>();
        services.AddSingleton<PersonalDataService>();
    }
}
