; Instalador do Softenge ModStudio (Inno Setup 6).
;
; Gerado por build-setup.ps1, que publica o programa com o .NET embutido (nada a
; instalar antes no PC de destino) e chama o ISCC com AppVersion/BuildDir.
;
; Instala:
;   {app} = C:\Program Files\Softenge ModStudio   programa
;   Menu Iniciar  → Softenge ModStudio
;   Área de trabalho → Softenge ModStudio          marcado por padrão
;   Arquivos .modstudio abrem no ModStudio (duplo clique)
;
; Os dados do usuário NÃO ficam em {app} e não são apagados na desinstalação:
;   %APPDATA%\Softenge\ModStudio\settings.json   configurações e projetos recentes
;   %TEMP%\ModStudio\                            base SQLite temporária da sessão
;
; Npcap: a licença gratuita não permite embuti-lo. O instalador só verifica se ele
; está instalado e, se não estiver, oferece abrir a página de download. Sem Npcap o
; ModStudio funciona; só a captura de rede (sniffer Modbus TCP) fica indisponível.
;
; Atualizar = rodar o instalador da versão nova por cima: mesmo AppId, mesma pasta.
; Sem assistente:  ModStudio-Setup-<v>.exe /VERYSILENT

#ifndef AppVersion
  #define AppVersion "0.0.0-dev"
#endif
#ifndef BuildDir
  #define BuildDir "build"
#endif

#define AppName "Softenge ModStudio"
#define AppExe  "ModStudio.exe"
#define NpcapUrl "https://npcap.com/#download"

[Setup]
; Não trocar o AppId: é por ele que uma versão nova reconhece a instalada.
AppId={{22E165F1-5AF4-4212-A5A2-01EA9D6953D3}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=Softenge
VersionInfoVersion={#AppVersion}
VersionInfoProductName={#AppName}
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
; Admin para instalar em Arquivos de Programas; quem não for administrador pode
; escolher "só para mim" no início, e aí vai para %LOCALAPPDATA%\Programs.
PrivilegesRequired=admin
PrivilegesRequiredOverridesAllowed=dialog
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
OutputDir={#BuildDir}\setup
OutputBaseFilename=ModStudio-Setup-{#AppVersion}
SetupIconFile=..\src\ModStudio.App\Assets\modstudio.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
; O Inno 6 esconde a tela de boas-vindas por padrão; ela é onde aparece a faixa com a marca.
DisableWelcomePage=no
; Marca Softenge nas etapas do assistente: faixa grafite com o símbolo nas telas de
; boas-vindas e de conclusão, e o símbolo no topo das demais. Vários tamanhos para o
; Inno escolher conforme a escala do Windows (100% a 250%). Feitos a partir de
; src\ModStudio.App\Assets, em BMP 24 bits (formato que todas as versões do Inno aceitam).
WizardImageFile=img\wizard-164x314.bmp,img\wizard-192x386.bmp,img\wizard-246x459.bmp,img\wizard-273x556.bmp,img\wizard-328x604.bmp,img\wizard-355x700.bmp,img\wizard-410x797.bmp
WizardSmallImageFile=img\wizard-small-55x55.bmp,img\wizard-small-64x68.bmp,img\wizard-small-83x80.bmp,img\wizard-small-92x97.bmp,img\wizard-small-110x106.bmp,img\wizard-small-119x123.bmp,img\wizard-small-138x140.bmp
; Associação do .modstudio: avisa o Explorer para atualizar os ícones.
ChangesAssociations=yes
; Fecha o ModStudio aberto antes de substituir o executável (Restart Manager).
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "ptbr"; MessagesFile: "compiler:Languages\BrazilianPortuguese.isl"

[Tasks]
Name: "desktopicon"; Description: "Criar atalho na área de trabalho"; GroupDescription: "Atalhos:"
Name: "assoc"; Description: "Abrir arquivos .modstudio com o ModStudio"; GroupDescription: "Arquivos:"

[InstallDelete]
; Publicação em pasta: DLLs de uma versão antiga que a nova não usa mais ficariam
; para trás. Só o que o publish gera, e só se a pasta já tem um ModStudio — nunca
; "{app}\*", que numa pasta escolhida errada apagaria tudo.
Type: files;          Name: "{app}\*.dll";  Check: JaInstalado
Type: files;          Name: "{app}\*.json"; Check: JaInstalado
Type: filesandordirs; Name: "{app}\runtimes"; Check: JaInstalado

[Files]
Source: "{#BuildDir}\publish\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Registry]
; HKA = HKLM na instalação para todos, HKCU na instalação "só para mim".
Root: HKA; Subkey: "Software\Classes\.modstudio"; ValueType: string; ValueName: ""; ValueData: "Softenge.ModStudio.Projeto"; Flags: uninsdeletevalue; Tasks: assoc
Root: HKA; Subkey: "Software\Classes\.modstudio\OpenWithProgids"; ValueType: string; ValueName: "Softenge.ModStudio.Projeto"; ValueData: ""; Flags: uninsdeletevalue; Tasks: assoc
Root: HKA; Subkey: "Software\Classes\Softenge.ModStudio.Projeto"; ValueType: string; ValueName: ""; ValueData: "Projeto do ModStudio"; Flags: uninsdeletekey; Tasks: assoc
Root: HKA; Subkey: "Software\Classes\Softenge.ModStudio.Projeto\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: "{app}\{#AppExe},0"; Tasks: assoc
Root: HKA; Subkey: "Software\Classes\Softenge.ModStudio.Projeto\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#AppExe}"" ""%1"""; Tasks: assoc

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"
Name: "{group}\Desinstalar {#AppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExe}"; Description: "Abrir o ModStudio"; Flags: nowait postinstall skipifsilent

[Code]
function JaInstalado: Boolean;
begin
  Result := FileExists(ExpandConstant('{app}\{#AppExe}'));
end;

{ Npcap instalado? A DLL na pasta do Npcap (System32\Npcap) ou a chave de registro
  que o instalador dele cria. O programa confere de novo ao abrir (Sobre / Captura). }
function NpcapInstalado: Boolean;
begin
  Result := FileExists(ExpandConstant('{sys}\Npcap\wpcap.dll'))
         or RegKeyExists(HKLM64, 'SOFTWARE\Npcap')
         or RegKeyExists(HKLM32, 'SOFTWARE\Npcap');
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  ErrorCode: Integer;
begin
  if (CurStep = ssPostInstall) and (not WizardSilent) and (not NpcapInstalado) then
  begin
    if MsgBox('O Npcap não está instalado neste computador.' + #13#10#13#10 +
              'Ele só é necessário para a captura de rede (sniffer Modbus TCP). ' +
              'Todo o resto do ModStudio funciona sem ele: mestre, escravo, análise, ' +
              'gráficos e captura serial.' + #13#10#13#10 +
              'Abrir agora a página de download do Npcap?',
              mbConfirmation, MB_YESNO) = IDYES then
      ShellExec('open', '{#NpcapUrl}', '', '', SW_SHOWNORMAL, ewNoWait, ErrorCode);
  end;
end;
