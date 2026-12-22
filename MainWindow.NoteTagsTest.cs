#if DEBUG
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Notchy;

/// <summary>The notes' tags (NOTCHY_NOTETAGSTEST, ~20 s): groups, menu, renaming, backup, the island's ribbon. Window away from the screen; no keys, no settings saved.</summary>
public partial class MainWindow
{
    private async Task NoteTagsTestAsync(string folder)
    {
        string log = Path.Combine(folder, "etiquetas.txt");
        File.WriteAllText(log, "");
        int fails = 0;
        void Check(string what, bool ok, string got = "") { if (!ok) fails++; File.AppendAllText(log, $"{(ok ? "ok  " : "ERRO")} {what}{(got.Length > 0 ? ": " + got : "")}{Environment.NewLine}"); }
        static void Click(UIElement e) => e.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = MouseLeftButtonUpEvent });
        _notesDontCommit = NotesWindow.DontCommit = NotesWindow.TestQuiet = true;
        string dir = Path.Combine(folder, "notas");
        Directory.CreateDirectory(dir);
        NotesStore.Folder = dir;
        NoteDrafts.Folder = Path.Combine(folder, "rascunhos");
        S.NotesPinned = new(); S.NotesRecent = new(); S.NotesTags = new(); S.NotesCard = ""; S.NotesTypingTold = true;
        S.NotesWindow = "-4000,100,1080,700,0";
        string P(string n) => Path.Combine(dir, n + ".md");
        var names = new[] { "Reunião de segunda", "Compras", "Roteiro do vídeo", "Receita de pão", "Curso de edição", "Ideias soltas" };
        for (int i = 0; i < names.Length; i++)
        {
            File.WriteAllText(P(names[i]), "Começo da nota " + names[i].ToLower());
            File.SetLastWriteTime(P(names[i]), DateTime.Now.AddHours(-i));
        }
        var w = NotesWindow.Open(P("Ideias soltas"));
        await Task.Delay(1500);
        Check("sem etiquetas: lista como antes", w.TestList == "TODAS, " + string.Join(", ", names), w.TestList);
        w.TestTags();
        await Task.Delay(500);
        Check("sem etiquetas: o menu já é o de criar", w.TestPart("Criar e usar") != null);
        await ShotAsync(folder, "e_0_menu_vazio", 0, w.TestTagCol);
        w.TestCloseTags();
        await ShotAsync(folder, "e_0_janela", 200, w.TestRoot);

        // ---- made from the menu
        async Task Make(string note, string tag, int color)
        {
            w.OpenFile(P(note));
            await Task.Delay(500);
            w.TestTags();
            await Task.Delay(300);
            if (w.TestPart("Nova etiqueta") is Border { Child: DockPanel } add) { Click(add); await Task.Delay(300); }
            ((TextBox)w.TestPart("")!).Text = tag;
            Click(w.TestTagCol.Children.OfType<System.Windows.Controls.Primitives.UniformGrid>().First().Children[color]);
            if (tag == "Casa") await ShotAsync(folder, "e_1_criando", 200, w.TestTagCol);
            Click(w.TestPart("Criar e usar")!);
            await Task.Delay(600);
        }
        await Make("Reunião de segunda", "Trabalho", 4);
        await Make("Compras", "Casa", 1);
        NoteTags.Put(P("Roteiro do vídeo"), NoteTags.All[0]);
        NoteTags.Put(P("Receita de pão"), NoteTags.All[1]);
        await Make("Curso de edição", "Estudo", 3);
        Check("grupos por etiqueta", w.TestList == "#Trabalho, Reunião de segunda, Roteiro do vídeo, #Casa, Compras, Receita de pão, #Estudo, Curso de edição, SEM ETIQUETA, Ideias soltas", w.TestList);
        Check("etiqueta embaixo do título", w.TestTagChip == "Estudo", w.TestTagChip);
        Check("data na cor da etiqueta, texto inteiro", w.TestMetaInk == NoteTags.All[2].Ink && w.TestMeta.StartsWith("Editada ") && w.TestMeta.Contains("  ·  Criada "), w.TestMeta);
        w.TestHoverDate(true);
        await Task.Delay(500);
        Check("criação aparece ao passar o mouse na data", w.TestCreatedShown);
        await ShotAsync(folder, "e_1b_data_mouse", 0, w.TestRoot);
        w.TestHoverDate(false);
        await ShotAsync(folder, "e_2_grupos", 300, w.TestRoot);
        w.TestTags();
        await ShotAsync(folder, "e_3_menu", 500, w.TestTagCol);

        // ---- another one, then none
        Click(w.TestPart("Casa")!);
        await Task.Delay(500);
        Check("trocar: uma etiqueta só", w.TestTagChip == "Casa" && NoteTags.All[2].Notes.Count == 0 && NoteTags.All[1].Notes.Count == 3, w.TestList);
        w.TestTags();
        await Task.Delay(300);
        Click(w.TestPart("Casa")!);
        await Task.Delay(300);
        Check("a mesma de novo: não tira", w.TestTagChip == "Casa");
        w.TestTags();
        await Task.Delay(300);
        Click(w.TestPart("Sem etiqueta")!);
        await Task.Delay(500);
        Check("sem etiqueta: a data volta ao rosa", w.TestMetaInk == Color.FromRgb(0xF0, 0x8C, 0xFF), $"{w.TestMetaInk}");
        Check("Sem etiqueta: tira", w.TestTagChip == "" && NoteTags.Of(P("Curso de edição")) == null);

        // ---- folded, searched, pinned
        w.TestFold(NoteTags.All[0]);
        await Task.Delay(400);
        Check("grupo fechado", w.TestList.StartsWith("#Trabalho, #Casa"), w.TestList);
        await ShotAsync(folder, "e_4_fechado", 0, w.TestRoot);
        w.TestFold(NoteTags.All[0]);
        w.OpenFile(P("Receita de pão"));
        await Task.Delay(500);
        w.TestPin();
        await Task.Delay(900);
        Check("fixada sobe no grupo da etiqueta e não repete", w.TestList.Contains("#Casa, Receita de pão, Compras") && !w.TestList.Contains("FIXADAS") && w.TestList.Split("Receita").Length == 2, w.TestList);
        await ShotAsync(folder, "e_5_fixada", 0, w.TestRoot);
        w.TestFold(NoteTags.All[1]);
        await Task.Delay(400);
        Check("grupo fechado ainda mostra a fixada", w.TestList.Contains("#Casa, Receita de pão, SEM ETIQUETA") && !w.TestList.Contains("Compras"), w.TestList);
        w.TestFold(NoteTags.All[1]);
        w.TestPin();
        w.OpenFile(P("Compras"));
        await Task.Delay(500);

        // ---- renamed, in the window and in the island
        w.TestTitle.Text = "Mercado";
        w.TestRename();
        Check("renomear leva a etiqueta", NoteTags.Of(P("Mercado"))?.Name == "Casa" && NoteTags.Of(P("Compras")) == null);

        // ---- backup: new PC, and the same notes without tags
        string other = Path.Combine(folder, "outro");
        var back = NotesBackup.Parse(JsonNode.Parse(NotesBackup.Pack(dir)!.ToJsonString()));
        var mine = S.NotesTags;
        S.NotesTags = new();
        back.Bring(other, new List<(string, byte[])>());
        var tagged = back.Tagging(other);
        Check("backup: PC novo traz as etiquetas", tagged.Count == 4 && tagged.Any(t => t.path == Path.Combine(other, "Mercado.md") && t.tag == "Casa" && t.color == 1), string.Join(" / ", tagged));
        var again = NotesBackup.Parse(JsonNode.Parse(NotesBackup.Pack(dir) is { } bare ? bare.ToJsonString() : "{}"));
        Check("backup sem etiquetas continua valendo", !again.Empty && again.Tagging(dir).Count == 0);
        back = NotesBackup.Parse(JsonNode.Parse(Packed(mine)));
        Check("backup: mesmas notas, sem etiqueta", back.Coming(dir) is { pictures: false, names.Count: 4 });
        S.NotesTags = mine;
        Check("backup: já etiquetadas não contam", back.Coming(dir).names.Count == 0);
        string Packed(List<NoteTag> tags) { var had = S.NotesTags; S.NotesTags = tags; try { return NotesBackup.Pack(dir)!.ToJsonString(); } finally { S.NotesTags = had; } }

        // ---- "Editar etiquetas": name, colour, delete and undo
        w.TestTags();
        await Task.Delay(300);
        Click(w.TestPart("Editar etiquetas")!);
        await ShotAsync(folder, "e_6_editar", 500, w.TestTagCol);
        var box = (TextBox)w.TestPart("Casa")!;
        box.Text = "Trabalho";
        Check("nome de outra etiqueta não entra", NoteTags.All[1].Name == "Casa");
        box.Text = " ";
        Check("nome vazio não entra", NoteTags.All[1].Name == "Casa");
        box.Text = "Mercadinho";
        Check("nome muda na hora", NoteTags.All[1].Name == "Mercadinho" && w.TestTagChip == "Mercadinho" && w.TestList.Contains("#Mercadinho"), w.TestList);
        Click(w.TestPart("Mudar a cor")!);
        await ShotAsync(folder, "e_7a_abrindo", 70, w.TestTagCol);
        await ShotAsync(folder, "e_7b_abrindo", 60, w.TestTagCol);
        await ShotAsync(folder, "e_7c_cores", 600, w.TestTagCol);
        static IEnumerable<DependencyObject> Down(DependencyObject d) => LogicalTreeHelper.GetChildren(d).OfType<DependencyObject>().SelectMany(c => Down(c).Prepend(c));
        Click(Down(w.TestTagCol).OfType<System.Windows.Controls.Primitives.UniformGrid>().First().Children[5]);
        await ShotAsync(folder, "e_7d_escolhida", 90, w.TestTagCol);
        await Task.Delay(500);
        await ShotAsync(folder, "e_7e_depois", 0, w.TestTagCol);
        Check("cor muda", NoteTags.All[0].Color == 5 && !Down(w.TestTagCol).OfType<System.Windows.Controls.Primitives.UniformGrid>().Any());
        Click(w.TestPart("Mudar a cor")!);
        Click(w.TestPart("Mudar a cor")!); // (at once: opened and closed while still coming out)
        await Task.Delay(500);
        Check("abrir e fechar rápido não deixa cores", NoteTags.All[0].Color == 5 && !Down(w.TestTagCol).OfType<System.Windows.Controls.Primitives.UniformGrid>().Any() && ((TextBox)w.TestPart("Trabalho")!).IsEnabled);
        var had = NoteTags.All[0].Notes.ToList();
        Click(w.TestPart("Apagar etiqueta")!);
        await Task.Delay(500);
        Check("apagar com um clique deixa as notas", NoteTags.All.Count == 2 && File.Exists(P("Roteiro do vídeo")) && !w.TestList.Contains("#Trabalho") && w.TestList.Contains("Roteiro do vídeo"), w.TestList);
        await ShotAsync(folder, "e_8_apagada", 0, w.TestRoot);
        NoteTags.Put(had[0], NoteTags.All[0]); // (another tag meanwhile: it keeps that one)
        Click(w.TestPart("Desfazer", w.TestGone!)!);
        await Task.Delay(400);
        Check("desfazer traz de volta no lugar", NoteTags.All[0].Name == "Trabalho" && NoteTags.All[0].Notes.SequenceEqual(had.Skip(1)) && NoteTags.Of(had[0])?.Name == "Mercadinho" && w.TestGone == null);
        Click(w.TestPart("Pronto")!);
        await ShotAsync(folder, "e_9_pronto", 500, w.TestTagCol);
        Click(w.TestPart("Editar etiquetas")!);
        while (NoteTags.All.Count > 0) { Click(w.TestPart("Apagar etiqueta")!); await Task.Delay(600); }
        Check("sem nenhuma: volta o de criar", w.TestPart("Criar e usar") != null && w.TestPart("Voltar") == null);
        Click(w.TestPart("Desfazer", w.TestGone!)!);
        w.TestCloseTags();
        await Task.Delay(6800);
        Check("aviso some sozinho", w.TestGone == null);

        // ---- the island: the ribbon, and a rename there
        w.Close();
        NoteTags.Put(P("Roteiro do vídeo"), NoteTags.Named("Trabalho", 4));
        NoteTags.Put(P("Curso de edição"), NoteTags.Named("Estudo", 3));
        _forcedState = IslandState.Expanded;
        _userTab = Tab.Notes;
        UpdateState();
        await Task.Delay(2500);
        SelectTab(Tab.Notes, false);
        OpenNote(P("Roteiro do vídeo"));
        await ShotAsync(folder, "e_A_ilha", 800);
        _noteTitle.Text = "Roteiro novo";
        RenameNote();
        Check("renomear na ilha leva a etiqueta", NoteTags.Of(P("Roteiro novo"))?.Name == "Trabalho");
        File.AppendAllText(log, (fails == 0 ? "TUDO OK" : $"{fails} erro(s)") + Environment.NewLine);
    }
}
#endif
