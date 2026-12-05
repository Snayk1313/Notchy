using System.Windows.Media;

namespace Notchy;

/// <summary>
/// What's new in this version, shown once on the island after an update (MainWindow.WhatsNew.cs) and from
/// Settings → About. Only versions with notes here show anything: small fixes (2.0.x) pass quietly.
/// Keep it in step with the release notes (the commit message that publishes the version).
/// </summary>
public static class WhatsNew
{
    /// <summary>The version these notes are for (major.minor).</summary>
    public const string Version = "3.0";

    public sealed record Highlight(string Art, Color Color, string TagPt, string TagEn, string TitlePt, string TitleEn, string TextPt, string TextEn)
    {
        public string Tag => Loc.Language == "en" ? TagEn : TagPt;
        public string Title => Loc.Language == "en" ? TitleEn : TitlePt;
        public string Text => Loc.Language == "en" ? TextEn : TextPt;
    }

    public sealed record Section(string TitlePt, string TitleEn, string[] ItemsPt, string[] ItemsEn)
    {
        public string Title => Loc.Language == "en" ? TitleEn : TitlePt;
        public string[] Items => Loc.Language == "en" ? ItemsEn : ItemsPt;
    }

    public static readonly Highlight[] Highlights =
    {
        new("widgets", Color.FromRgb(0xFF, 0xB0, 0x60), "Novo", "New", "Widgets na página inicial", "Home page widgets",
            "Monte a página inicial do seu jeito: escolha os widgets, o tamanho e a ordem de cada um, com novos como Monitor do PC, Relógio e Calendário.",
            "Build the home page your way: pick the widgets, their size and order, with new ones like PC Monitor, Clock and Calendar."),
        new("shelf", Color.FromRgb(0x5E, 0xD6, 0xB0), "Novo", "New", "Ações na prateleira", "Shelf actions",
            "Converta imagens (PNG, JPG, WEBP, até GIF animado), reduza, compacte em .zip e renomeie sem abrir outro programa.",
            "Convert images (PNG, JPG, WEBP, even animated GIFs), shrink, zip and rename without opening another app."),
        new("notices", Color.FromRgb(0xB9, 0xA6, 0xFF), "Novo", "New", "Não perturbe", "Do not disturb",
            "Um toque na aba de notificações e as novas só entram na lista: nada aparece na ilha nem toca.",
            "One tap in the notifications tab and new ones only go to the list: nothing shows on the island or makes a sound."),
    };

    public static readonly Section[] Sections =
    {
        new("Página inicial (nova)", "Home page (new)",
            new[]
            {
                "Widgets em vários tamanhos, de um quadradinho até a largura toda. O que não cabe vai para outras páginas.",
                "Para editar, toque no lápis ao lado de “Notchy” ou segure um widget: dá para tirar, mudar o tamanho, arrastar para outro lugar, trocar o visual e adicionar novos.",
                "Widgets novos: Monitor do PC (uso do processador, da placa de vídeo e da memória), Relógio, Calendário, Dispositivos, Copiados e Downloads.",
                "Os widgets têm botões próprios, como pausar e pular a música ou ligar o alarme, sem abrir a aba. O Clima mostra a cidade, a máxima, a mínima e quando vai chover."
            },
            new[]
            {
                "Widgets in several sizes, from a small square to the full width. What doesn't fit goes on more pages.",
                "To edit, tap the pencil next to “Notchy” or hold a widget: you can remove it, resize it, drag it elsewhere, change its look and add new ones.",
                "New widgets: PC Monitor (processor, graphics card and memory use), Clock, Calendar, Devices, Copied and Downloads.",
                "Widgets have their own buttons, like pausing and skipping music or turning on the alarm, without opening the tab. Weather shows the city, the high, the low and when it will rain."
            }),
        new("Ilha aberta", "Open island",
            new[]
            {
                "No topo, todas as abas têm a mesma altura: trocar de aba não faz mais a ilha crescer e encolher.",
                "Fonte nova, que fica igual em qualquer PC.",
                "Relógio com “Timer · Alarmes” no lugar do título e uma faixa com o próximo alarme e os tempos mais usados.",
                "A rodinha do mouse não muda mais o volume na ilha; as listas e os widgets continuam com a rodinha."
            },
            new[]
            {
                "At the top, every tab is the same height: switching tabs no longer makes the island grow and shrink.",
                "A new font that looks the same on any PC.",
                "Clock with “Timer · Alarms” in place of the title and a strip with the next alarm and your most used times.",
                "The mouse wheel no longer changes the volume on the island; lists and widgets keep their wheel."
            }),
        new("Prateleira", "Shelf",
            new[]
            {
                "••• no arquivo abre as ações: converter, reduzir, compactar e renomear, com menus animados. O arquivo novo entra ao lado do original, com Desfazer.",
                "Um GIF animado convertido para WEBP continua animado.",
                "Com poucos arquivos, eles aparecem grandes, com prévia; com muitos, em duas fileiras.",
                "Mande arquivos para a prateleira pelo Explorador, em “Enviar para → Notchy”."
            },
            new[]
            {
                "••• on a file opens its actions: convert, shrink, zip and rename, with animated menus. The new file lands next to the original, with Undo.",
                "An animated GIF converted to WEBP stays animated.",
                "With few files they show big, with a preview; with many, in two rows.",
                "Send files to the shelf from Explorer with “Send to → Notchy”."
            }),
        new("Notificações", "Notifications",
            new[]
            {
                "Não perturbe: botão “☾” na aba de notificações. Ligado, o sino vira lua e uma luazinha lilás aparece na ilha fechada.",
                "Notificação longa abre no lugar: clique no título para ler tudo, com “Abrir no app” e “Copiar”. Na ilha, o mouse em cima faz ela crescer.",
                "A página de notificações abre e atualiza mais rápido."
            },
            new[]
            {
                "Do not disturb: a “☾” button in the notifications tab. When on, the bell becomes a moon and a little lilac moon shows on the closed island.",
                "A long notification opens in place: click its title to read it all, with “Open in app” and “Copy”. On the island, hovering makes it grow.",
                "The notifications page opens and updates faster."
            }),
        new("Notchy Chat", "Notchy Chat",
            new[]
            {
                "Os botões (Corrigir, Traduzir, Explicar, Resumir) agem no texto que você digitou na caixa do chat.",
                "Com o Claude Code, as respostas começam bem mais rápido.",
                "Entrar no Claude Code com um clique: em Configurações › Notchy Chat, o botão Entrar abre o login no navegador e o Notchy percebe sozinho quando você termina."
            },
            new[]
            {
                "The buttons (Fix, Translate, Explain, Summarize) work on the text you typed in the chat box.",
                "With Claude Code, answers start much sooner.",
                "Sign in to Claude Code in one click: in Settings › Notchy Chat, the Sign in button opens the login in your browser and Notchy notices on its own when you're done."
            }),
        new("Melhorias", "Improvements",
            new[]
            {
                "Copiados: a busca acha o que você copiou mesmo com as palavras fora de ordem ou longe uma da outra, sem ligar para maiúsculas e acentos. Novo filtro de cores.",
                "Captura: agora reconhece as partes da janela também em programas onde antes só dava para capturar a janela inteira.",
                "Configurações: exporte e importe as suas configurações em Sobre › Backup, escolhendo o que levar. Senhas e contas conectadas nunca vão no arquivo.",
                "Downloads e Configurações com o visual revisto."
            },
            new[]
            {
                "Copied: search finds what you copied even with the words out of order or far apart, ignoring capitals and accents. A new colours filter.",
                "Capture: it now recognises the parts of the window in apps where before you could only capture the whole window.",
                "Settings: export and import your settings in About › Backup, choosing what to take. Passwords and connected accounts never go in the file.",
                "Downloads and Settings with a refreshed look."
            }),
        new("Correções", "Fixes",
            new[]
            {
                "A capa do álbum aparece também nas músicas do Spotify que chegavam sem capa.",
                "O Não perturbe do foco silenciava até os sons da interface; agora silencia só os avisos.",
                "Um arquivo apagado fora do Notchy sai da prateleira sozinho.",
                "Músicas e vídeos com título muito longo não fazem mais a ilha crescer sem parar: o nome é cortado com “…”.",
                "“Limpar textos” nos Copiados apagava também as cores.",
                "Quando o login do Claude Code vencia, o Chat mostrava um erro técnico em inglês; agora explica o que fazer e leva às configurações."
            },
            new[]
            {
                "The album cover also shows for Spotify songs that arrived without one.",
                "Focus do not disturb muted even the interface sounds; now it only mutes alerts.",
                "A file deleted outside Notchy leaves the shelf on its own.",
                "Songs and videos with very long titles no longer make the island grow endlessly: the name is cut with “…”.",
                "“Clear texts” in Copied also deleted the colours.",
                "When Claude Code's login expired, Chat showed a technical error; now it says what to do and takes you to the settings."
            }),
    };
}
