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
    public const string Version = "3.1";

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
        new("notes", Color.FromRgb(0xF0, 0x8C, 0xFF), "Novo", "New", "Notchy Notas", "Notchy Notes",
            "Um bloco de notas dentro do Notchy: escreva na ilha ou em uma janela própria, com tarefas, imagens, etiquetas e tudo salvo sozinho.",
            "A notepad inside Notchy: write on the island or in its own window, with to-dos, pictures, tags and everything saved on its own."),
        new("noteai", Color.FromRgb(0xE8, 0x82, 0x5F), "Novo", "New", "Peça uma nota pronta", "Ask for a finished note",
            "Diga o que precisa, responda a algumas perguntas e o Claude pesquisa e escreve a nota na sua frente, até com fotos.",
            "Say what you need, answer a few questions, and Claude researches and writes the note in front of you, even with photos."),
        new("notices", Color.FromRgb(0xB9, 0xA6, 0xFF), "Melhor", "Better", "Conversas e códigos", "Chats and codes",
            "As mensagens de cada conversa ficam juntas em um cartão só, em balões. E um código de acesso que chega na notificação é copiado com um clique.",
            "Each chat's messages stay together on a single card, in bubbles. And an access code that arrives in a notification is copied in one click."),
    };

    public static readonly Section[] Sections =
    {
        new("Notchy Notas (novo)", "Notchy Notes (new)",
            new[]
            {
                "Uma aba na ilha para anotar rápido e uma janela para escrever com calma. As notas da sua pasta são salvas sozinhas.",
                "Títulos, negrito, listas, caixas de tarefa, links e imagens, pelos botões ou enquanto você digita. Com corretor em português e inglês.",
                "Etiquetas coloridas separam as notas em grupos, as mais importantes ficam fixadas no topo e a busca mostra o trecho encontrado em cada uma.",
                "Apagou sem querer? O Desfazer aparece na hora, e a nota também fica na Lixeira do Windows.",
                "Também abre arquivos de texto do seu PC: clique com o botão direito no arquivo e use “Abrir com → Notchy Notas”.",
                "As notas são arquivos comuns, em uma pasta que você escolhe. Em Configurações › Notas dá para mudar a pasta, o tamanho da letra e o som ao digitar."
            },
            new[]
            {
                "A tab on the island for quick notes and a window to write at ease. The notes in your folder are saved on their own.",
                "Headings, bold, lists, to-dos, links and pictures, from the buttons or as you type. With a spell checker in Portuguese and English.",
                "Coloured tags split your notes into groups, the most important stay pinned at the top, and search shows the passage found in each one.",
                "Deleted one by mistake? Undo shows up right away, and the note is also in the Windows Recycle Bin.",
                "It also opens text files from your PC: right-click the file and use “Open with → Notchy Notes”.",
                "Notes are ordinary files, in a folder you choose. In Settings › Notes you can change the folder, the text size and the typing sound."
            }),
        new("Claude nas notas", "Claude in your notes",
            new[]
            {
                "O botão ✦ ao lado de “Nova nota” cria uma nota inteira a partir do seu pedido. Dá para parar no meio e trocar as fotos depois.",
                "Em uma nota já escrita: resumir, organizar em tópicos, virar lista de tarefas, melhorar a escrita, traduzir ou pedir outra coisa.",
                "Funciona com o mesmo assistente que você usa no Notchy Chat."
            },
            new[]
            {
                "The ✦ button next to “New note” creates a whole note from your request. You can stop halfway and change the photos later.",
                "On a note you already wrote: summarize, organize into topics, turn into a to-do list, improve the writing, translate or ask for something else.",
                "It works with the same assistant you use in Notchy Chat."
            }),
        new("Anotar de qualquer lugar", "Take notes from anywhere",
            new[]
            {
                "Nota rápida: Win+Alt+Q abre um cartão na ilha. Escreva, aperte Enter e pronto.",
                "Guarde em uma nota o que está nos Copiados, na Prateleira ou em uma captura de tela.",
                "Widget Notas na página inicial: marque e adicione tarefas sem abrir a nota."
            },
            new[]
            {
                "Quick note: Win+Alt+Q opens a card on the island. Write, press Enter and you're done.",
                "Keep in a note what's in Copied, on the Shelf or in a screenshot.",
                "Notes widget on the home page: tick and add to-dos without opening the note."
            }),
        new("Notificações", "Notifications",
            new[]
            {
                "Nos apps de mensagem, cada conversa vira um cartão só. A setinha mostra as últimas mensagens em balões, e clicar em uma delas abre a conversa no app.",
                "Quando a notificação traz um código de acesso, um botão copia só o código. Ele não fica guardado nos Copiados."
            },
            new[]
            {
                "In messaging apps, each chat becomes a single card. The little arrow shows the latest messages in bubbles, and clicking one opens the chat in the app.",
                "When a notification brings an access code, a button copies just the code. It isn't kept in Copied."
            }),
        new("Melhorias", "Improvements",
            new[]
            {
                "As Notificações e os Copiados abrem mais rápido, mesmo com a lista cheia.",
                "A busca dos Copiados mostra quantos itens encontrou.",
                "As barras de rolagem agora podem ser arrastadas.",
                "O backup pode levar as notas e as imagens delas. Ao importar, nenhuma nota sua é substituída."
            },
            new[]
            {
                "Notifications and Copied open faster, even with a full list.",
                "Search in Copied shows how many items it found.",
                "Scroll bars can now be dragged.",
                "The backup can take your notes and their pictures. When importing, none of your notes is replaced."
            }),
        new("Correções", "Fixes",
            new[]
            {
                "Os sons do Notchy podiam sair com chiado, cortados ou parar de tocar depois de muito tempo com ele aberto.",
                "A lista de notificações podia parar de responder aos cliques.",
                "Na janela de Configurações maximizada, os botões do topo apareciam cortados."
            },
            new[]
            {
                "Notchy's sounds could come out with a hiss, get cut off or stop playing after it had been open for a long time.",
                "The notifications list could stop responding to clicks.",
                "With the Settings window maximized, the buttons at the top were cut off."
            }),
    };
}
