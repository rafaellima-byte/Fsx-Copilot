# FSX CoPilot v4 — Shared Cockpit para FSX: Steam Edition

Mod de cabine compartilhada (*Shared Cockpit*) de codigo aberto para **Microsoft Flight Simulator X: Steam Edition**, composto por um servidor local em **Node.js (Express + WebSocket)** e uma ponte leve em **C# (.NET 4.8 + SimConnect)** com HUD flutuante integrado.

## Recursos da Versao 4 (Fase 4)

- **Voo Sincronizado a 60 Hz com Autoridade Exclusiva:** apenas o Piloto no Comando (**PF**) controla manche, pedais, trim e manetes (Throttle/Prop/Mixture 1-4). No PC do Copiloto (**PM**), os eixos locais ficam mascarados via SimConnect para eliminar conflitos fisicos ou visuais. Troca instantanea via **Passar Manche + Manetes (Your Controls)**.
- **Cabine Bidirecional *Last-Writer-Wins*:** 64 variaveis de cabine (MCP/Piloto Automatico, radios COM/NAV, OBS, transponder, QNH, 10 circuitos de luzes, eletrica, bombas, valvulas, magnetos, starters, flaps, trem, spoilers, autobrake) sincronizadas sem "dono fixo".
- **HUD Flutuante sobre o FSX (`F9`) + Avisos Nativos na Tela:** mini-painel *Always-on-Top* recolhivel em formato de pilula/bolinha (modo Janela/Borderless) com troca de controle, checklist interativa e Mod Menu, aliado a avisos nativos no topo do simulador via `SimConnect.Text`.
- **Checklists Adaptaveis em JSON (`server/checklists/`):** deteccao automatica por aeronave (`yak40.json`, `b737.json`, `baron58.json`, `generico.json`), suporte a **auto-check** vinculado a variaveis do simulador e importacao/exportacao de checklists pelo painel web.
- **Mapa ao Vivo + Aproximacao Rapida para Final:** acompanhamento em tempo real com trilha de voo, importacao de planos `.pln` do FSX e teleporte estabilizado na rampa de 3 graus (5 NM, 8 NM ou distancia personalizada) com sincronia instantanea (`SNAP`) para os dois simuladores.
- **Analise de Pouso (Caixa-Preta):** calcula automaticamente razao de descida (`fpm`), forca G, inclinacao e velocidade no toque da pista.
- **Mod Menu v2 Sincronizado com Checkpoint e Break Rapido:** salva automaticamente o estado do aviao antes dos efeitos, permite desligar toggles de forma limpa, **Reverter ao Checkpoint** em 1 clique ou **Estabilizar / Salvar Voo** instantaneamente.

## Seguranca e Transparencia

- Todo o trafego ocorre diretamente entre o PC do Host e o do Copiloto (via rede local, Radmin VPN ou ZeroTier) na porta TCP `3100`. Nenhum dado e enviado para servidores externos.
- O codigo-fonte completo do servidor e do executavel C# esta disponivel neste repositorio para compilacao local.
- A biblioteca `Microsoft.FlightSimulator.SimConnect.dll` nao e distribuida no repositorio — cada usuario utiliza a copia oficial da propria instalacao do FSX:SE.

## Requisitos

- **Windows 10/11** com **FSX: Steam Edition** (ambos os pilotos devem carregar a mesma aeronave em *Free Flight*, sem usar o multiplayer interno do jogo).
- **Host:** [Node.js 18+](https://nodejs.org/) e [.NET SDK](https://dotnet.microsoft.com/download) (para compilar o Bridge `.NET 4.8` em `x86`).
- **Copiloto:** instalar o runtime `SimConnect.msi` da pasta do FSX (`...\FSX\SDK\Core Utilities Kit\SimConnect SDK\lib\SimConnect.msi`) apenas na primeira vez.

## Instalacao e Compilacao (Host)

1. Copie `Microsoft.FlightSimulator.SimConnect.dll` da sua pasta do FSX:SE para `bridge/lib/`:
   ```powershell
   # Exemplo de origem na Steam:
   # C:\Program Files (x86)\Steam\steamapps\common\FSX\SDK\Core Utilities Kit\SimConnect SDK\lib\managed\Microsoft.FlightSimulator.SimConnect.dll
   ```
2. Instale as dependencias do servidor:
   ```powershell
   cd server
   npm install
   ```
3. Compile o Bridge em 32 bits (`x86` / `net48`):
   ```powershell
   cd ../bridge
   dotnet build -c Release
   ```
4. Crie seus scripts pessoais copiando os exemplos (arquivos `*.local.bat` sao ignorados pelo `.gitignore`):
   - Copie `iniciar-host.example.bat` para `iniciar-host.local.bat`.
   - Copie `iniciar-copiloto.example.bat` para `iniciar-copiloto.local.bat` e configure o IP da sua VPN/LAN.
5. Libere a porta TCP `3100` no Firewall do Windows do Host.

## Como Voar

1. **Host:** execute `iniciar-host.local.bat` (sobe o servidor, abre o painel em `http://localhost:3100` e conecta o Bridge). Entre no FSX em **Free Flight** e clique em **Fly Now**.
2. **Copiloto:** entre na mesma rede (Radmin VPN / ZeroTier / LAN), carregue **exatamente a mesma aeronave** no FSX e execute o `iniciar-copiloto.local.bat` junto com a pasta `net48`.
3. **HUD dentro do jogo:** jogue em modo Janela / Borderless para ver a pilula flutuante no canto da tela e use **`F9`** para expandir ou recolher (ou passe `--no-overlay` se preferir apenas os avisos nativos na tela).

## Criando Checklists Personalizadas

Adicione qualquer arquivo `.json` na pasta `server/checklists/` (ou importe diretamente pela aba **Checklist** no painel web):

```json
{
  "id": "meu-aviao",
  "name": "Meu Aviao - Checklist",
  "aircraftMatch": ["Cessna", "172"],
  "phases": [
    {
      "name": "Antes da Decolagem",
      "items": [
        { "id": "bat", "text": "Bateria ligada", "autoCheck": { "var": "battery", "op": "==", "value": 1 } },
        { "id": "flaps", "text": "Flaps para decolagem", "autoCheck": { "var": "flaps", "op": ">=", "value": 1 } },
        { "id": "brief", "text": "Briefing de decolagem concluido" }
      ]
    }
  ]
}
```
