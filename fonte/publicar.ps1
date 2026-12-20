# Publica o TELAR no repositório justinocosta007/telar (separado do Concorde), igual ao Concorde:
# raiz com README, LICENSE, telar-setup.exe e o site (index.html, telar.exe, version.json para a atualização
# automática), código em fonte\ e o instalador também na Release. Uso (no terminal com o gh logado): .\publicar.ps1
$ErrorActionPreference = 'Continue'
$gh = 'C:\Program Files\GitHub CLI\gh.exe'
$env:PATH = 'C:\Program Files\Git\cmd;' + $env:PATH
$repo = 'justinocosta007/telar'
$root = Split-Path $PSScriptRoot
Start-Transcript -Path (Join-Path $root 'publicar.log') -Force | Out-Null

$versao = [int]([regex]::Match((Get-Content "$PSScriptRoot\Telar.cs" -Raw), 'const int Versao = (\d+)').Groups[1].Value)
"Versão $versao"

# v31: antes de publicar, confere que o que vai para o site é o que o build.ps1 gerou e assinou. Um version.json que não
# bate com o telar.exe ou com o instalador faria todos os TELARs recusarem a atualização (e o conserto só viria com outra)
$arquivosFonte = 'Telar.cs', 'Visual.cs', 'TelaTV.cs', 'Setup.cs', 'ChavePublica.cs', 'tailscale-acl-telar.json', 'build.ps1', 'setup.manifest', 'LICENCAS.txt', 'TELAR.ico', 'publicar.ps1'
function Parar($motivo) { "NÃO PUBLIQUEI: $motivo"; Stop-Transcript | Out-Null; exit 1 }
foreach ($f in "$root\site\telar.exe", "$root\site\version.json", "$root\site\index.html", "$root\TELAR-Setup.exe", "$root\README.md", "$root\LICENSE") { if (-not (Test-Path $f)) { Parar "falta o arquivo $f (rode o build.ps1)" } }
foreach ($f in $arquivosFonte) { if (-not (Test-Path "$PSScriptRoot\$f")) { Parar "falta o arquivo fonte\$f" } }
$vj = Get-Content "$root\site\version.json" -Raw | ConvertFrom-Json
if ([int]$vj.version -ne $versao) { Parar "o site\version.json é da versão $($vj.version) e o código é da $versao (rode o build.ps1)" }
$exeSha = (Get-FileHash "$root\site\telar.exe" -Algorithm SHA256).Hash.ToLowerInvariant()
$setupSha = (Get-FileHash "$root\TELAR-Setup.exe" -Algorithm SHA256).Hash.ToLowerInvariant()
if ($vj.sha256 -ne $exeSha) { Parar "o site\telar.exe não é o que foi assinado (rode o build.ps1)" }
if ($vj.setup_sha256 -ne $setupSha) { Parar "o TELAR-Setup.exe não é o que foi assinado (rode o build.ps1)" }
$chavePublica = [regex]::Match((Get-Content "$PSScriptRoot\ChavePublica.cs" -Raw), 'Publica = "([^"]+)"').Groups[1].Value
if ($chavePublica -eq '') { Parar "não achei a chave pública em fonte\ChavePublica.cs (rode o build.ps1)" }
$conferidor = New-Object System.Security.Cryptography.RSACryptoServiceProvider
$conferidor.PersistKeyInCsp = $false
$conferidor.FromXmlString($chavePublica)
$assinado = [Text.Encoding]::UTF8.GetBytes("TELAR|$versao|$exeSha|$setupSha")
if (-not $conferidor.VerifyData($assinado, [Convert]::FromBase64String($vj.sig), [Security.Cryptography.HashAlgorithmName]::SHA256, [Security.Cryptography.RSASignaturePadding]::Pkcs1)) { Parar "a assinatura do site\version.json não confere com a chave pública (rode o build.ps1)" }
"Conferido: version.json, telar.exe e instalador batem com a assinatura"
# v31: a chave privada de publicação nunca vai para o GitHub. Se algum arquivo da lista tiver pedaços dela, para tudo
# (as marcas são montadas em pedaços para este próprio arquivo não ser confundido com uma chave)
$marcas = '<Inverse' + 'Q>|<D' + 'P>|<D' + 'Q>|<P>[A-Za-z0-9+/=]{40,}</P>|<D>[A-Za-z0-9+/=]{40,}</D>|PRIVATE' + ' KEY'
foreach ($f in ($arquivosFonte | ForEach-Object { "$PSScriptRoot\$_" }) + "$root\README.md", "$root\site\index.html", "$root\site\version.json") {
  if ($f -like '*.ico') { continue }
  if ((Get-Content $f -Raw) -match $marcas) { Parar "o arquivo $f contém uma chave privada" }
}

& $gh auth setup-git | Out-Null
$clone = Join-Path $env:TEMP 'telar-repo'
Remove-Item $clone -Recurse -Force -ErrorAction SilentlyContinue
git clone --depth 1 "https://github.com/$repo.git" $clone
if ($LASTEXITCODE -ne 0) { "Não clonou o repositório."; Stop-Transcript | Out-Null; exit 1 }

"Copiando arquivos..."
Copy-Item "$root\site\index.html", "$root\site\telar.exe", "$root\site\version.json", "$root\README.md", "$root\LICENSE" $clone -Force
Copy-Item "$root\TELAR-Setup.exe" "$clone\telar-setup.exe" -Force
New-Item -ItemType Directory -Force "$clone\fonte" | Out-Null
foreach ($f in $arquivosFonte) {
  Copy-Item "$PSScriptRoot\$f" "$clone\fonte\$f" -Force
}

Push-Location $clone
git config user.name 'justinocosta007'
git config user.email 'justinocosta007@users.noreply.github.com'
git add -A
git commit -q -m "TELAR v$versao" -m "Co-Authored-By: Claude Fable 5.2 <noreply@anthropic.com>"
git push origin HEAD:main
$push = $LASTEXITCODE
Pop-Location
if ($push -ne 0) { "O envio pelo Git falhou."; Stop-Transcript | Out-Null; exit 1 }

& $gh api -X POST "repos/$repo/pages" -f 'source[branch]=main' -f 'source[path]=/' --jq .html_url 2>$null | Out-Null

"Publicando o instalador na Release v$versao..."
& $gh release view "v$versao" --repo $repo 2>$null | Out-Null
$jaExiste = ($LASTEXITCODE -eq 0)
# o mesmo instalador com outro nome: no PC de um amigo em outra cidade, instala como PC Forte e já liga o Tailscale
Copy-Item "$root\TELAR-Setup.exe" "$root\TELAR-Acesso-Remoto.exe" -Force
if ($jaExiste) {
  # v31: a Release já existe: troca os instaladores pelos de agora. O version.json que acabou de ir para o site traz o
  # SHA-256 DESTE instalador; se o da Release ficasse o antigo, o TELAR recusaria o instalador baixado ("não confere")
  "  a Release v$versao já existe: atualizando os instaladores dela"
  & $gh release upload "v$versao" "$root\TELAR-Setup.exe" "$root\TELAR-Acesso-Remoto.exe" --repo $repo --clobber
} else {
  & $gh release create "v$versao" "$root\TELAR-Setup.exe" "$root\TELAR-Acesso-Remoto.exe" --repo $repo --title "TELAR v$versao" --notes "TELAR-Setup.exe: instalador único. Rode nos dois PCs: escolha PC Forte na sala e PC da TV na TV. TELAR-Acesso-Remoto.exe: para o PC de alguém em outra cidade que você vai acessar e controlar; instala e liga o acesso pela internet (Tailscale) sozinho." --latest
}
"PRONTO"
Stop-Transcript | Out-Null
