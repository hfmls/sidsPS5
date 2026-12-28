# The UI sends only an action name. Data and translations stay in Tcl variables.
package require Tk 8.6
wm withdraw .
wm title . sidsPS5
wm geometry . 1040x720
wm minsize . 850 580
set busy 0
set cancelled 0
set action {}
proc act {name} {
    if {!$::busy && $::action eq ""} {set ::action $name}
}
proc tr {key} {return $::lang($key)}
proc button {parent key label {style TButton}} {
    ttk::button $parent.$key -text $label -command [list act $key] -style $style
    pack $parent.$key -side left -padx {0 8}
}
proc row {w} {ttk::frame $w; pack $w -fill x -pady 6}
proc title {w label} {
    ttk::label $w -text $label -style Title.TLabel
    pack $w -anchor w -pady {0 12}
}
proc field {w label var {mask ""}} {
    row $w
    ttk::label $w.l -text $label -width 22
    ttk::entry $w.e -textvariable ::$var -show $mask -width 34
    pack $w.l $w.e -side left
}
proc gridlist {w columns {height 7}} {
    ttk::frame $w
    ttk::treeview $w.t -columns [dict keys $columns] -show headings -selectmode browse -height $height -yscrollcommand [list $w.s set]
    ttk::scrollbar $w.s -command [list $w.t yview]
    dict for {key info} $columns {
        lassign $info name width
        $w.t heading $key -text $name -anchor w
        $w.t column $key -width $width -minwidth 55
    }
    pack $w.s -side right -fill y
    pack $w.t -expand 1 -fill both
    pack $w -fill both -expand 1 -pady 8
}
proc selectRow {w} {return [lindex [$w selection] 0]}
proc center {w} {
    update idletasks
    set x [expr {max(0,[winfo rootx .]+([winfo width .]-[winfo reqwidth $w])/2)}]
    set y [expr {max(0,[winfo rooty .]+([winfo height .]-[winfo reqheight $w])/2)}]
    wm geometry $w +$x+$y
}
proc dialog {} {
    set ::answer 0
    toplevel .d -background white
    wm title .d sidsPS5
    wm transient .d .
    wm protocol .d WM_DELETE_WINDOW {destroy .d}
    ttk::frame .d.f -padding 22
    pack .d.f -fill both -expand 1
    ttk::label .d.f.h -text $::heading -style Title.TLabel -wraplength 580
    pack .d.f.h -anchor w -pady {0 12}
    ttk::frame .d.f.body
    set b .d.f.body
    text $b.t -height 8 -width 66 -wrap word -relief flat -highlightthickness 0 -font TkDefaultFont -background white -foreground #233452 -yscrollcommand [list $b.s set]
    $b.t insert end $::message
    $b.t configure -state disabled
    ttk::scrollbar $b.s -command [list $b.t yview]
    pack $b.s -side right -fill y
    pack $b.t -expand 1 -fill both
    pack $b -fill both -expand 1
    if {$::ask} {
        ttk::entry .d.f.input -textvariable ::value
        pack .d.f.input -fill x -pady 10
        focus .d.f.input
    }
    row .d.f.actions
    ttk::button .d.f.actions.ok -text $::ok -style Primary.TButton -command {set ::answer 1; destroy .d}
    pack .d.f.actions.ok -side right
    if {$::confirm} {
        ttk::button .d.f.actions.cancel -text [tr {Cancelar}] -command {destroy .d}
        pack .d.f.actions.cancel -side right -padx 10
        focus .d.f.actions.cancel
    }
    bind .d <Escape> {destroy .d}
    center .d
    grab .d
    tkwait window .d
    return $::answer
}
proc startJob {} {
    set ::busy 1
    set ::cancelled 0
    set ::percent 0
    toplevel .job
    wm title .job sidsPS5
    wm transient .job .
    wm protocol .job WM_DELETE_WINDOW {set ::cancelled 1}
    ttk::frame .job.f -padding 24
    ttk::label .job.f.text -textvariable ::progress -width 55 -wraplength 440
    ttk::progressbar .job.f.bar -variable ::percent -length 440
    ttk::button .job.f.cancel -text [tr {Cancelar}] -command {set ::cancelled 1}
    pack .job.f
    pack .job.f.text .job.f.bar -fill x -pady 8
    pack .job.f.cancel -anchor e -pady {10 0}
    center .job
    grab .job
    update
}
proc endJob {} {destroy .job; set ::busy 0}

ttk::style theme use clam
font configure TkDefaultFont -family "DejaVu Sans" -size 10
ttk::style configure . -background white -foreground #182d4e -font TkDefaultFont -bordercolor #d9e2ef
ttk::style configure Title.TLabel -font {"DejaVu Sans" 15 bold}
ttk::style configure TButton -padding {11 7} -background #f0f4fa -relief flat
ttk::style map TButton -background {active #dfeaf9}
ttk::style configure Primary.TButton -background #1758c7 -foreground white -bordercolor #1758c7 -lightcolor #1758c7 -darkcolor #1758c7
ttk::style map Primary.TButton -background {active #134cae} -foreground {disabled #bacdf0}
ttk::style configure TEntry -padding 7
ttk::style configure TCombobox -padding 6
ttk::style configure TNotebook -background #eef3fb -borderwidth 0 -tabmargins {18 10 0 0}
ttk::style configure TNotebook.Tab -padding {14 10} -background #eef3fb
ttk::style map TNotebook.Tab -background {selected white} -foreground {selected #1252bd}
ttk::style configure Treeview -rowheight 32 -fieldbackground white
ttk::style configure Treeview.Heading -background #f2f6fc -padding 7
ttk::style map Treeview -background {selected #daeaff} -foreground {selected #133f91}
ttk::style configure TProgressbar -background #1758c7
frame .top -background #142e57
label .top.app -text "sidsPS5" -background #142e57 -foreground white -font {"DejaVu Sans" 16 bold}
label .top.status -textvariable status -background #142e57 -foreground #c9dfff -font TkDefaultFont
pack .top.app -side left -padx 24 -pady 16
pack .top.status -side right -padx 24
pack .top -fill x
ttk::notebook .n
pack .n -fill both -expand 1
foreach {id text} [list home [tr {Início}] tools [tr {Ferramentas}] ps [tr {A minha PS5}] files [tr {Ficheiros}] send [tr {Enviar payload}] settings [tr {Definições}]] {
    ttk::frame .n.$id -padding {24 20}
    .n add .n.$id -text $text
}
set h .n.home
title $h.title [tr {Resumo}]
ttk::label $h.news -textvariable news -wraplength 750
row $h.a
button $h.a connect [tr {Ligar à PS5}] Primary.TButton
button $h.a check [tr {Verificar agora}]
button $h.a batch [tr {Atualizações}]
button $h.a demo [tr {Ver com dados de exemplo}]
ttk::button $h.changes -textvariable changes -command {act changes}
gridlist $h.list [dict create tool [list [tr {Ferramenta}] 260] has [list [tr {Tens}] 140] version [list [tr {Última}] 140] state [list [tr {Estado}] 170]]
bind $h.list.t <Double-1> {act details}

set t .n.tools
row $t.a
ttk::label $t.a.label -text [tr {Procurar}]
ttk::entry $t.a.filter -textvariable search
pack $t.a.label $t.a.filter -side left -padx {0 12}
bind $t.a.filter <KeyRelease> {act filter}
button $t.a refresh [tr {Verificar agora}]
button $t.a installZip [tr {Instalar ZIP…}]
button $t.a favorite [tr {Adicionar aos favoritos}]
ttk::button $t.ignore -command {act ignore}
gridlist $t.list [dict create tool [list [tr {Ferramenta}] 230] cat [list [tr {Categoria}] 165] version [list [tr {Última}] 120] state [list [tr {Estado}] 155]]
bind $t.list.t <<TreeviewSelect>> {describe}
ttk::label $t.desc -textvariable description -wraplength 760 -justify left
pack $t.desc -fill x -pady 8
row $t.b
button $t.b install [tr {Instalar}] Primary.TButton
button $t.b download [tr {Descarregar}]
button $t.b how [tr {Como instalar}]
button $t.b notes [tr {Novidades desta versão}]
button $t.b restore [tr {Repor ZIP anterior}]
proc describe {} {
    set id [selectRow .n.tools.list.t]
    set ::description ""
    foreach b {install download how notes restore} {.n.tools.b.$b state disabled}
    .n.tools.a.favorite state disabled
    pack forget .n.tools.ignore
    if {$id eq ""} return
    if {$::ignoreLabel($id) ne ""} {
        .n.tools.ignore configure -text $::ignoreLabel($id)
        pack .n.tools.ignore -anchor w -after .n.tools.desc
    }
    .n.tools.a.favorite state !disabled
    .n.tools.a.favorite configure -text $::favoriteLabel($id)
    set ::description $::desc($id)
    foreach b {how notes} {.n.tools.b.$b state !disabled}
    if {$::hasfile($id)} {.n.tools.b.download state !disabled}
    if {$::caninstall($id)} {.n.tools.b.install state !disabled}
    if {$::backup($id)} {.n.tools.b.restore state !disabled}
    .n.tools.b.install configure -text $::verb($id)
}

set p .n.ps
row $p.profiles
ttk::combobox $p.profiles.list -state readonly -width 22
pack $p.profiles.list -side left -padx {0 10}
bind $p.profiles.list <<ComboboxSelected>> {act useProfile}
button $p.profiles saveProfile [tr {Guardar perfil…}]
button $p.profiles forget [tr {Esquecer}]
field $p.ip [tr {IP da PS5}] ip
field $p.port [tr {Porta FTP}] port
field $p.user [tr {Utilizador}] user
field $p.pass [tr {Palavra-passe}] pass *
row $p.a
button $p.a scan [tr {Ligar}] Primary.TButton
button $p.a discover [tr {Procurar na rede}]
button $p.a report [tr {Copiar relatório}]
ttk::checkbutton $p.a.anon -text [tr {Relatório anónimo}] -variable ::anonymous -command {act preferences}
pack $p.a.anon -side left
gridlist $p.list [dict create app [list [tr {App}] 300] id {ID 140} version [list [tr {Versão}] 130]] 3

set f .n.files
row $f.a
button $f.a up ↑
button $f.a data /data
button $f.a homebrew [tr {Homebrew}]
button $f.a reload [tr {Atualizar a pasta}]
button $f.a upload [tr {Enviar ficheiros…}] Primary.TButton
button $f.a folder [tr {Enviar pasta…}]
row $f.nav
ttk::menubutton $f.nav.star -text [tr {Favoritos}] -menu $f.nav.star.m
menu $f.nav.star.m -tearoff 0
menu $f.nav.star.m.remove -tearoff 0
menu $f.nav.star.m.recent -tearoff 0
ttk::menubutton $f.nav.backup -text [tr {Configurações…}] -menu $f.nav.backup.m
menu $f.nav.backup.m -tearoff 0
$f.nav.backup.m add command -label [tr {Guardar configurações…}] -command {act backupConfig}
$f.nav.backup.m add command -label [tr {Repor configurações…}] -command {act restoreConfig}
ttk::label $f.nav.path -textvariable folder
pack $f.nav.star $f.nav.backup $f.nav.path -side left -padx {0 10}
row $f.search
ttk::label $f.search.label -text [tr {Procurar nesta pasta}]
ttk::entry $f.search.box -textvariable fileSearch -width 26
ttk::label $f.search.space -textvariable freeSpace
pack $f.search.label $f.search.box -side left -padx {0 10}
pack $f.search.space -side right
set fileSearch ""
set freeSpace ""
bind $f.search.box <KeyRelease> {act fileFilter}
bind $f.search.box <Escape> {set ::fileSearch ""; act fileFilter}
bind . <Control-f> {if {[.n select] eq ".n.files"} {focus .n.files.search.box; .n.files.search.box selection range 0 end}}
proc folderMenu {} {
    set m .n.files.nav.star.m
    $m delete 0 end
    $m.remove delete 0 end
    $m.recent delete 0 end
    $m add command -label $::toggleFolder -command {act toggleFolder} -state [expr {$::listed ? "normal" : "disabled"}]
    if {[llength $::bookmarks]} {$m add separator}
    set i 0
    foreach name $::bookmarks {
        $m add command -label $name -command [list chooseFolder bookmark $i]
        if {!$::listed || $name ne $::folder} {
            $m.remove add command -label $name -command [list chooseFolder forgetFolder $i]
        }
        incr i
    }
    if {[$m.remove index end] ne "none"} {
        $m add separator
        $m add cascade -label [tr {Remover dos favoritos}] -menu $m.remove
    }
    if {[llength $::recent]} {
        set i 0
        foreach name $::recent {
            $m.recent add command -label $name -command [list chooseFolder recentFolder $i]
            incr i
        }
        $m add cascade -label [tr {Pastas recentes}] -menu $m.recent
    }
}
proc chooseFolder {action i} {set ::chosen $i; act $action}
gridlist $f.list [dict create name [list [tr {Nome}] 480] size [list [tr {Tamanho}] 150]]
bind $f.list.t <Double-1> {act open}
bind $f.list.t <Return> {act open}
row $f.b
button $f.b open [tr {Abrir}]
button $f.b get [tr {Descarregar…}]
button $f.b new [tr {Nova pasta}]
button $f.b rename [tr {Mudar o nome…}]
button $f.b move [tr {Mover…}]
button $f.b delete [tr {Apagar…}]
row $f.c
button $f.c run [tr {Instalar na PS5…}]
button $f.c paste [tr {Mover para aqui}]
button $f.c stopMove [tr {Não mover}]
proc fileActions {} {
    set id [selectRow .n.files.list.t]
    foreach b {open get rename move delete} {.n.files.b.$b state [expr {$id eq "" ? "disabled" : "!disabled"}]}
    foreach b {paste stopMove} {.n.files.c.$b state [expr {$::moving eq "" ? "disabled" : "!disabled"}]}
    .n.files.c.run state disabled
    if {$id ne "" && $::verbFile($id) ne ""} {
        .n.files.c.run configure -text $::verbFile($id)
        .n.files.c.run state !disabled
    }
}
bind $f.list.t <<TreeviewSelect>> {fileActions}
set moving ""
fileActions
set s .n.send
title $s.title [tr {Enviar payload}]
row $s.a
button $s.a payload [tr {Escolher ficheiro…}] Primary.TButton
ttk::label $s.a.types -text ".elf  /  .bin"
pack $s.a.types -side left -padx 8
field $s.uri [tr {Endereço do payload}] uri
row $s.b
button $s.b sendUri [tr {Enviar}]
title $s.history [tr {Últimos envios}]
gridlist $s.list [dict create name [list [tr {Nome}] 240] target [list [tr {Onde}] 220] result [list [tr {Estado}] 250]]

set d .n.settings
title $d.title [tr {Definições}]
row $d.language
ttk::label $d.language.l -text [tr {Idioma}] -width 22
ttk::combobox $d.language.c -state readonly -values $languages -width 32
pack $d.language.l $d.language.c -side left
$d.language.c current $language
field $d.fw [tr {Firmware da PS5}] fw
field $d.hours [tr {Horas entre verificações}] hours
row $d.options
ttk::checkbutton $d.options.offline -text [tr {Modo offline}] -variable ::offline -command {act preferences}
ttk::checkbutton $d.options.notify -text [tr {Avisar no fim das transferências com a app minimizada}] -variable ::notify -command {act preferences}
pack $d.options.offline $d.options.notify -side left -padx {0 16}
row $d.update
ttk::checkbutton $d.update.auto -text [tr {Atualizar o sidsPS5 automaticamente}] -variable ::autoApp -command {act autoApp}
pack $d.update.auto -side left -padx {0 18}
button $d.update appUpdate [tr {Atualizar agora}]
ttk::label $d.note -textvariable ::updateNote -wraplength 710
pack $d.note -anchor w
field $d.token [tr {Token do GitHub}] token *
row $d.a
button $d.a save [tr {Guardar}] Primary.TButton
button $d.a cleanup [tr {Limpar downloads antigos…}]
button $d.a news [tr {Novidades desta versão}]
row $d.b
button $d.b exportPrefs [tr {Exportar preferências…}]
button $d.b importPrefs [tr {Importar preferências…}]
ttk::label $d.path -textvariable location -wraplength 740
pack $d.path -anchor w -pady 6
set search ""
set uri ""
wm protocol . WM_DELETE_WINDOW {act quit}
bind .n <<NotebookTabChanged>> {if {[.n select] eq ".n.files" && !$::listed && !$::offline} {act reload}}
