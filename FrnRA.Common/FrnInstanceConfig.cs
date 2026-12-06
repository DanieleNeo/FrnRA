using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace FrnRA.Common
{
    public sealed class FrnInstanceConfig : ClientConfig
    {
        public string Url { get; set; }

        public FrnPackageConfig Alterfrn { get; set; }
        public FrnPackageConfig Frnnet { get; set; }

        public CameraConfig Camera { get; set; }

        public (FrnClientKind Kind, string Url) GetActivePackage()
        {
            var alterEnabled = Alterfrn?.Enabled == true;
            var netEnabled = Frnnet?.Enabled == true;
            string url;
            if (Alterfrn == null && Frnnet == null && !string.IsNullOrWhiteSpace(Url))
                url = Url;
            else
            {
                if (alterEnabled == netEnabled)
                    throw new FormatException("Attivare esattamente uno tra alterfrn e frnnet.");
                url = alterEnabled ? Alterfrn.Url : Frnnet.Url;
            }

            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
                throw new FormatException("Specificare un URL HTTP o HTTPS valido per il client attivo.");

            return (netEnabled ? FrnClientKind.FrnNet : FrnClientKind.AlterFrn, uri.AbsoluteUri);
        }
    }

    public sealed class FrnPackageConfig
    {
        public bool Enabled { get; set; }
        public string Url { get; set; }
    }
}
