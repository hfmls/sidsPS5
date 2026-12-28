using System;
using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Data;
using System.Windows.Markup;
using System.Windows.Media;
using SidsPS5.Core;
using static SidsPS5.Core.Lang;

namespace SidsPS5
{
    /// <summary>Significado de uma cor: nunca se usa cor sem significado.</summary>
    enum Tone { Neutral, Ok, Warn, Bad }

    enum Page { Home, Tools, Ps5, Files, Send, Settings }

    /// <summary>Resposta a uma pergunta. No também quando o utilizador fecha a janela da pergunta.</summary>
    enum Choice { No, Yes, Other }

    /// <summary>Um ecrã da app.</summary>
    interface IView
    {
        /// <summary>Volta a mostrar os dados. Nunca pode apagar o que o utilizador está a escrever.</summary>
        void Refresh();
        /// <summary>Chamado ao entrar no ecrã; argument é opcional (por exemplo, o id de uma ferramenta).</summary>
        void Open(string argument);
    }

    /// <summary>Textos e cores partilhados por todos os ecrãs.</summary>
    static class Ui
    {
        public static CultureInfo Culture => Lang.Current.Culture;

        public static string StatusText(ToolState t)
        {
            if (t.Covered) return T("Incluído no nexHEN");
            if (t.Sent) return T("Enviado");
            switch (t.Status)
            {
                case ToolStatus.Current: return T("Atualizado");
                case ToolStatus.Outdated: return T("Desatualizado");
                case ToolStatus.Installed: return T("Instalado");
                case ToolStatus.NotInstalled: return t.PendingPackage != null ? T("Copiado, por instalar") : T("Não instalado");
                default: return T("Por analisar");
            }
        }

        public static Tone StatusTone(ToolState t) =>
            t.Status == ToolStatus.Current || t.Covered || t.Sent ? Tone.Ok : t.Status == ToolStatus.Outdated ? Tone.Warn : Tone.Neutral;

        /// <summary>«1.2.0 → 1.3.0», ou só a versão que se conhece.</summary>
        public static string VersionText(ToolState t)
        {
            var latest = t.Latest?.Available == true ? ShortTag(t.Latest.Tag) : null;
            if (t.Status == ToolStatus.Outdated && t.Version != null && latest != null) return $"{t.Version} → {latest}";
            return t.Version ?? (latest != null ? T("última: {0}", latest) : "");
        }

        /// <summary>Uma versão como se lê: «v1.50» → «1.50», e só o início do código de um commit.</summary>
        public static string ShortTag(string tag) => Regex.Replace(Regex.Replace(tag, "^v(?=[0-9])", ""), "[0-9a-f]{12,}", m => m.Value.Substring(0, 7));

        /// <summary>«há 5 min», «ontem», «12 dez».</summary>
        public static string Ago(string utc)
        {
            if (!DateTime.TryParse(utc, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var when)) return T("nunca");
            var age = DateTime.UtcNow - when;
            if (age.TotalMinutes < 1) return T("agora mesmo");
            if (age.TotalMinutes < 60) return T("há {0} min", (int)age.TotalMinutes);
            if (age.TotalHours < 24) return T("há {0} h", (int)age.TotalHours);
            var local = when.ToLocalTime();
            return local.Date == DateTime.Today.AddDays(-1) ? T("ontem") : Day(local);
        }

        /// <summary>Data de uma release («2026-12-26») em formato curto.</summary>
        public static string Day(string date) =>
            DateTime.TryParse(date, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var day) ? Day(day) : "";

        /// <summary>O formato traduz-se: «16 dez», «Dec 16», «16. Dez».</summary>
        public static string Day(DateTime when) => when.ToString(when.Year == DateTime.UtcNow.Year ? T("d MMM") : T("d MMM yyyy"), Culture);

        public static string Size(long bytes)
        {
            if (bytes < 1024) return bytes + "\u00A0B";
            var value = (double)bytes;
            var unit = -1;
            while (value >= 1024 && unit < 3) { value /= 1024; unit++; }
            return value.ToString(value < 10 ? "0.0" : "0", Culture) + new[] { "\u00A0KB", "\u00A0MB", "\u00A0GB", "\u00A0TB" }[unit];
        }

        /// <summary>O que dizer quando algo falha.</summary>
        public static string Explain(Exception e) => e is Ps5Exception ? e.Message
            : Streams.IsLocalError(e) ? T("O Windows não deixou usar um ficheiro do PC ({0}). Fecha o programa que o está a usar, ou liberta espaço no disco, e tenta de novo.", e.Message.TrimEnd('.'))
            : T("Erro inesperado: {0}", e.Message);

        /// <summary>Lê um texto que mudou aos leitores de ecrã: em WPF, LiveSetting sozinho não os avisa.</summary>
        public static void Announce(UIElement text) => UIElementAutomationPeer.CreatePeerForElement(text).RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);

        public static Brush Brush(Tone tone) => (Brush)Application.Current.Resources[tone == Tone.Neutral ? "Muted" : tone.ToString()];

        /// <summary>Abre uma página no browser do utilizador ou uma pasta no Explorador. Só endereços web e pastas existentes.</summary>
        public static void OpenExternal(string target)
        {
            var isWeb = Uri.TryCreate(target, UriKind.Absolute, out var uri) && (uri.Scheme == "http" || uri.Scheme == "https");
            if (isWeb || System.IO.Directory.Exists(target)) Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
        }
    }

    /// <summary>Velocidade e tempo que falta de uma transferência: «85 MB/s, faltam 7 min».</summary>
    class Pace
    {
        readonly Stopwatch _clock = Stopwatch.StartNew();
        double _speed, _time;
        long _done;

        public string Text(long done, long total)
        {
            var seconds = _clock.Elapsed.TotalSeconds - _time;
            if (seconds >= 1)
            {
                var now = (done - _done) / seconds;
                _speed = _speed == 0 ? now : 0.7 * _speed + 0.3 * now; // Sem saltos de um segundo para o outro.
                (_done, _time) = (done, _time + seconds);
            }
            if (_speed < 1) return "";
            var minutes = (int)Math.Ceiling((total - done) / _speed / 60);
            var left = minutes <= 1 ? T("falta menos de 1 min") : minutes < 60 ? T("faltam {0} min", minutes) : T("faltam {0} h {1} min", minutes / 60, minutes % 60);
            return $"{Ui.Size((long)_speed)}/s, {left}";
        }
    }

    /// <summary>Texto traduzido em XAML: Text="{local:T 'A minha PS5'}".</summary>
    class TExtension : MarkupExtension
    {
        readonly string _text;
        public TExtension(string text) { _text = text; }
        public override object ProvideValue(IServiceProvider services) => Lang.T(_text);
    }

    /// <summary>Visível quando há texto para mostrar.</summary>
    class HasValueConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
            string.IsNullOrEmpty(value as string) ? Visibility.Collapsed : Visibility.Visible;

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
    }

    class ToneConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => Ui.Brush(value is Tone tone ? tone : Tone.Neutral);
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
    }
}
