# Walkie-Talkie

Push-to-talk entre computadores da mesma rede de casa. A voz vai direta de PC para PC (UDP na rede local), sem passar pela internet.

- **F9** (manter carregado): falar
- **F10**: chamar (campainha nos outros PCs)
- Duplo clique no ícone junto ao relógio: definições

## Publicar uma nova versão

1. No GitHub: **Releases › Draft a new release**
2. Em *Choose a tag* escreve a versão nova, por exemplo `v1.2.0`, e escolhe *Create new tag*
3. **Publish release**

O GitHub Actions compila o `WalkieTalkie.exe` (2–4 min) e junta-o à release. Todos os PCs verificam as releases a cada 6 horas (e 30 s depois de arrancar) e atualizam-se sozinhos quando ninguém está a falar.

## Compilar localmente

```
dotnet publish -c Release -o out
```
