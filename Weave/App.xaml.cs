using System.Windows;
using Weave.Data;

namespace Weave
{
    public partial class App : Application
    {
        public static WeaveDb Db { get; private set; } = null!;

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            Db = new WeaveDb();

            Db.Initialize();
        }
    }
}
