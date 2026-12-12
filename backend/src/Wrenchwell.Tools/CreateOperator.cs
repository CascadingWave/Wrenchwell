using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Data;
using Wrenchwell.Modules.Platform;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Tools;

/// <summary>
/// create-operator --email e --name n --password-file path (PLT-43 AC8, bootstrap of the first operator): a console
/// administrator in the operator realm, as ww_operator. The password is read from a file and never printed; there are no
/// default credentials. The second factor is enrolled at the operator's first sign-in.
/// </summary>
public static class CreateOperator
{
    public static async Task<int> RunAsync(IServiceProvider sp, string[] args)
    {
        string? Arg(string name) => args.SkipWhile(a => a != name).Skip(1).FirstOrDefault();
        var email = Arg("--email") ?? throw new InvalidOperationException("create-operator needs --email <address>.");
        var name = Arg("--name") ?? throw new InvalidOperationException("create-operator needs --name <full name>.");
        var file = Arg("--password-file") ?? throw new InvalidOperationException("create-operator needs --password-file <path> (never a password on the command line).");
        var password = DatabaseOptions.ReadSecretFile(file);
        await using var scope = sp.CreateAsyncScope();
        var db = scope.ServiceProvider.GetService<PlatformDbContext>() ?? throw new InvalidOperationException("WW_Db__OperatorPasswordFile is required for create-operator.");
        var minLength = scope.ServiceProvider.GetRequiredService<Microsoft.Extensions.Options.IOptions<OperatorOptions>>().Value.PasswordMinLength;
        var id = await OperatorAccountService.CreateBootstrapAsync(db, scope.ServiceProvider.GetRequiredService<IClock>(), email, name, password, minLength);
        Console.WriteLine($"create-operator ok: console administrator {id} created; the second factor is enrolled at first sign-in");
        return 0;
    }
}
