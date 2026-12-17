# UraDialer — Sistema de URA e Atendimento

![C#](https://img.shields.io/badge/C%23-239120?style=for-the-badge&logo=csharp&logoColor=white)
![.NET](https://img.shields.io/badge/.NET-512BD4?style=for-the-badge&logo=dotnet&logoColor=white)
![WPF](https://img.shields.io/badge/WPF-Desktop-0078D4?style=for-the-badge&logo=windows&logoColor=white)
![XAML](https://img.shields.io/badge/XAML-Interface-0C54C2?style=for-the-badge)

Aplicação desktop desenvolvida em **C# / WPF** para automação de atendimento e discagem (URA/VoIP), com foco em organização modular, interface responsiva e separação de responsabilidades.

---

## Funcionalidades
- Interface desktop construída com **WPF/XAML** e temas customizados
- Gerenciamento de fluxo de atendimento e discagem (**URA/VoIP**)
- Estrutura preparada para validação e integração via API (`LicenseApi`)
- Separação clara entre modelos de dados, serviços e visualização

---

## Tecnologias e Linguagens Utilizadas
- **C#** (lógica de negócio e serviços)
- **.NET / WPF** (aplicação desktop)
- **XAML** (construção da interface gráfica e estilos)

---

## Estrutura do Projeto
```text
UraDialer/
├── Models/       # Modelos e entidades de dados
├── Services/     # Regras de negócio e integrações
├── Views/        # Telas e componentes visuais
├── Themes/       # Estilos e temas da interface
├── LicenseApi/   # Módulo de validação/API
└── App.xaml      # Configuração e inicialização da aplicação

```

---

## Como executar
1. Clone este repositório:
   ```bash
   git clone [https://github.com/offhyuj-B/Ura-atendimento.git](https://github.com/offhyuj-B/Ura-atendimento.git)
   ```
2. Abra o arquivo `UraDialer.csproj` no **Visual Studio**.
3. Restaure as dependências do .NET e execute o projeto (`F5`).
