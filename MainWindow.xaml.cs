using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using UraDialer.Models;
using UraDialer.Services;

namespace UraDialer;

public partial class MainWindow : Window
{
    private static readonly object QuickCallContext = new();
    private readonly SipEngine _sipEngine = new();
    private readonly AudioConverter _audioConverter = new();
    private readonly ListImporter _listImporter = new();
    private readonly CampaignDialer _campaignDialer;
    private readonly ObservableCollection<string> _sessionLogs = new();
    private readonly ObservableCollection<DialListItem> _dialItems = new();
    private readonly ObservableCollection<UraAudioMapping> _uraMappings = new();
    private readonly ObservableCollection<AudioDeviceOption> _audioOutputDevices = new();
    private readonly ObservableCollection<AudioDeviceOption> _microphoneDevices = new();
    private readonly UraFlow _uraFlow = new();
    private readonly LicenseService _licenseService;
    private readonly string _licenseKey;
    private readonly string _hwid;
    private readonly CancellationTokenSource _licenseMonitorCancellation = new();
    private byte[]? _quickAudioPcm;
    private bool _quickCallActive;
    private bool _isCampaignRunning;
    private bool _licenseValid;
    private bool _isInitializingAudioDevices;
    private bool _callAudioPlaybackEnabled = true;
    private string _quickDigits = string.Empty;

    public MainWindow(
        LicenseService licenseService,
        string licenseKey,
        string hwid,
        LicenseResponse licenseResponse)
    {
        if (!licenseResponse.Valid)
        {
            throw new InvalidOperationException("Uma licença válida é necessária para abrir o sistema.");
        }

        InitializeComponent();
        _licenseService = licenseService;
        _licenseKey = licenseKey;
        _hwid = hwid;
        _licenseValid = licenseResponse.Valid;
        _campaignDialer = new CampaignDialer(_sipEngine);
        DialListGrid.ItemsSource = _dialItems;
        LogItems.ItemsSource = _sessionLogs;
        UraMappingsList.ItemsSource = _uraMappings;
        UpdateLicenseStatus(licenseResponse);

        foreach (var digit in "0123456789*#")
        {
            var mapping = new UraAudioMapping { Digit = digit };
            _uraMappings.Add(mapping);
            _uraFlow.Responses[digit] = mapping;
        }

        _sipEngine.StatusChanged += status => Dispatcher.Invoke(() => UpdateStatus(status));
        _sipEngine.LogReceived += message => Dispatcher.Invoke(() => AddLog(message));
        _campaignDialer.LogReceived += message => Dispatcher.Invoke(() => AddLog(message));
        _campaignDialer.StateChanged += state => Dispatcher.Invoke(() => UpdateCampaignState(state));
        _campaignDialer.ProgressChanged += (_, _, _) => Dispatcher.Invoke(() =>
        {
            UpdateProgressDisplay();
            RefreshActionButtons();
        });
        InitializeAudioDeviceControls();
        Closed += (_, _) =>
        {
            _licenseMonitorCancellation.Cancel();
            _campaignDialer.Dispose();
            _sipEngine.Dispose();
            _licenseMonitorCancellation.Dispose();
        };
        _ = MonitorLicenseAsync(_licenseMonitorCancellation.Token);

        UpdateProgressDisplay();
        RefreshActionButtons();
    }

    private async void RegisterButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_licenseValid)
        {
            AddLog("A licença não está válida; a conta SIP não pode ser registrada.");
            return;
        }

        if (_sipEngine.IsRegistered || StatusText.Text == "REGISTRANDO")
        {
            _sipEngine.StopRegistration();
            return;
        }

        if (!int.TryParse(PortTextBox.Text, out var port))
        {
            AddLog("A porta SIP deve ser um número válido.");
            return;
        }

        try
        {
            await _sipEngine.StartRegistrationAsync(CreateSipConfig(port));
        }
        catch (Exception)
        {
            UpdateStatus("Erro");
            AddLog("Não foi possível iniciar o registro SIP. Confira os dados da conta e tente novamente.");
        }
    }

    private void ImportListButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Importar lista de números",
            Filter = "Listas TXT ou CSV (*.txt;*.csv)|*.txt;*.csv",
            CheckFileExists = true,
            Multiselect = false
        };

        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            var imported = _listImporter.Import(dialog.FileName);
            var knownNumbers = new HashSet<string>(_dialItems.Select(item => item.Number), StringComparer.Ordinal);
            var newItems = imported.Where(item => knownNumbers.Add(item.Number)).ToArray();
            foreach (var item in newItems)
            {
                _dialItems.Add(item);
            }

            AddLog($"Importados {newItems.Length} número(s) novo(s) de {Path.GetFileName(dialog.FileName)}.");
            UpdateProgressDisplay();
            RefreshActionButtons();
        }
        catch (Exception)
        {
            AddLog("Não foi possível importar a lista. Confira o arquivo TXT ou CSV.");
            MessageBox.Show(this, "Não foi possível importar a lista. Confira o arquivo TXT ou CSV.",
                "Erro ao importar lista", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void StartQueueButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_licenseValid || StatusText.Text != "CONECTADO")
        {
            AddLog("Registre a conta SIP antes de iniciar a fila.");
            return;
        }

        if (_uraFlow.WelcomeAudioPcm is not { Length: > 0 })
        {
            AddLog("Selecione o áudio de Boas-vindas na aba Fluxo de URA.");
            MainTabs.SelectedIndex = 1;
            return;
        }

        if (!int.TryParse(LinesTextBox.Text, out var lines) ||
            !int.TryParse(IntervalTextBox.Text, out var interval) ||
            !int.TryParse(TimeoutTextBox.Text, out var timeout) ||
            lines is < 1 or > 10 || interval < 0 || timeout < 1)
        {
            AddLog("Linhas simultâneas: 1–10; intervalo: zero ou mais; tempo limite: pelo menos 1 segundo.");
            return;
        }

        if (!int.TryParse(PortTextBox.Text, out var port) || port is < 1 or > 65535)
        {
            AddLog("Informe uma porta SIP válida entre 1 e 65535.");
            return;
        }

        try
        {
            _isCampaignRunning = true;
            RefreshActionButtons();
            await _campaignDialer.StartAsync(
                _dialItems.ToArray(),
                CreateSipConfig(port),
                _uraFlow,
                lines,
                interval,
                timeout);
        }
        catch (Exception)
        {
            AddLog("Não foi possível iniciar a fila. Confira os dados da conta e os controles configurados.");
        }
        finally
        {
            _isCampaignRunning = false;
            RefreshActionButtons();
        }
    }

    private void PauseQueueButton_Click(object sender, RoutedEventArgs e)
    {
        if (_campaignDialer.IsPaused)
        {
            _campaignDialer.Resume();
        }
        else
        {
            _campaignDialer.Pause();
        }
    }

    private void StopQueueButton_Click(object sender, RoutedEventArgs e)
    {
        _campaignDialer.Stop();
    }

    private void ClearListButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isCampaignRunning)
        {
            return;
        }

        _dialItems.Clear();
        UpdateProgressDisplay();
        AddLog("Lista limpa.");
        RefreshActionButtons();
    }

    private void ExportButton_Click(object sender, RoutedEventArgs e)
    {
        if (_dialItems.Count == 0)
        {
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = "Exportar resultado da lista",
            Filter = "Arquivo CSV (*.csv)|*.csv",
            DefaultExt = ".csv",
            AddExtension = true,
            FileName = "resultados-ura.csv"
        };

        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            var csv = new StringBuilder();
            csv.AppendLine("Número,Status,Dígitos DTMF,Último evento");
            foreach (var item in _dialItems)
            {
                csv.Append(CsvField(item.Number)).Append(',')
                    .Append(CsvField(item.Status)).Append(',')
                    .Append(CsvField(item.DtmfDigits)).Append(',')
                    .Append(CsvField(item.LastEvent)).AppendLine();
            }

            File.WriteAllText(dialog.FileName, csv.ToString(), new UTF8Encoding(true));
            AddLog($"CSV exportado por solicitação do usuário: {Path.GetFileName(dialog.FileName)}.");
        }
        catch (Exception)
        {
            AddLog("Não foi possível exportar o arquivo CSV.");
            MessageBox.Show(this, "Não foi possível exportar o arquivo CSV.",
                "Erro ao exportar CSV", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void WelcomeAudioButton_Click(object sender, RoutedEventArgs e)
    {
        var audio = await SelectAndConvertAudioAsync("Selecionar áudio de Boas-vindas");
        if (audio is null)
        {
            return;
        }

        _uraFlow.WelcomeAudioPath = audio.Value.Path;
        _uraFlow.WelcomeAudioPcm = audio.Value.Pcm;
        WelcomeAudioName.Text = Path.GetFileName(audio.Value.Path);
        AddLog("Áudio de Boas-vindas carregado em memória.");
        RefreshActionButtons();
    }

    private async void ResponseAudioButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: char digit })
        {
            return;
        }

        var audio = await SelectAndConvertAudioAsync($"Selecionar áudio para {digit}");
        if (audio is null)
        {
            return;
        }

        var mapping = _uraFlow.Responses[digit];
        mapping.FilePath = audio.Value.Path;
        mapping.PcmAudio = audio.Value.Pcm;
        UraMappingsList.Items.Refresh();
        AddLog($"Resposta DTMF {digit} carregada em memória.");
    }

    private async void InvalidAudioButton_Click(object sender, RoutedEventArgs e)
    {
        var audio = await SelectAndConvertAudioAsync("Selecionar áudio de dígito inválido");
        if (audio is null)
        {
            return;
        }

        _uraFlow.InvalidAudioPath = audio.Value.Path;
        _uraFlow.InvalidAudioPcm = audio.Value.Pcm;
        InvalidAudioName.Text = Path.GetFileName(audio.Value.Path);
        AddLog("Áudio de dígito inválido carregado em memória.");
    }

    private async void QuickAudioButton_Click(object sender, RoutedEventArgs e)
    {
        var audio = await SelectAndConvertAudioAsync("Selecionar áudio do teste rápido");
        if (audio is null)
        {
            return;
        }

        _quickAudioPcm = audio.Value.Pcm;
        QuickAudioName.Text = Path.GetFileName(audio.Value.Path);
        RefreshActionButtons();
    }

    private async void QuickDialButton_Click(object sender, RoutedEventArgs e)
    {
        if (_quickAudioPcm is not { Length: > 0 })
        {
            AddLog("Selecione o áudio do teste rápido antes de discar.");
            return;
        }

        if (!int.TryParse(PortTextBox.Text, out var port))
        {
            AddLog("A porta SIP deve ser um número válido.");
            return;
        }

        _quickCallActive = true;
        _quickDigits = string.Empty;
        QuickDtmfDisplay.Text = "—";
        RefreshActionButtons();
        try
        {
            var flow = new UraFlow { WelcomeAudioPcm = _quickAudioPcm };
            await _sipEngine.RunCallAsync(
                CreateSipConfig(port),
                QuickDestinationTextBox.Text.Trim(),
                flow,
                60,
                digit => Dispatcher.Invoke(() =>
                {
                    _quickDigits += digit;
                    QuickDtmfDisplay.Text = _quickDigits;
                }),
                callContext: QuickCallContext);
        }
        catch (Exception)
        {
            AddLog("Não foi possível iniciar o teste rápido. Confira os dados e tente novamente.");
        }
        finally
        {
            _quickCallActive = false;
            RefreshActionButtons();
        }
    }

    private void QuickHangupButton_Click(object sender, RoutedEventArgs e)
    {
        _sipEngine.EndCall();
    }

    private async void QuickLiveVoiceButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!await _sipEngine.SetLiveVoiceAsync(QuickCallContext, enabled: true))
            {
                AddLog("Aguarde a chamada ser atendida para ativar a conversa por voz.");
            }
        }
        catch (InvalidOperationException exception)
        {
            AddLog(exception.Message);
        }
        catch (Exception)
        {
            AddLog("Não foi possível ativar o microfone e o alto-falante. Verifique os dispositivos de áudio do Windows.");
        }

        RefreshActionButtons();
    }

    private async void QuickAudioModeButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await _sipEngine.SetLiveVoiceAsync(QuickCallContext, enabled: false);
        }
        catch (Exception)
        {
            AddLog("Não foi possível retornar ao áudio da URA.");
        }

        RefreshActionButtons();
    }

    private async void CampaignLiveVoiceButton_Click(object sender, RoutedEventArgs e)
    {
        if (DialListGrid.SelectedItem is not DialListItem item)
        {
            AddLog("Selecione na tabela a chamada em andamento para falar ao vivo.");
            return;
        }

        try
        {
            if (!await _campaignDialer.SetLiveVoiceAsync(item, enabled: true))
            {
                AddLog("Aguarde a chamada selecionada ser atendida para ativar a conversa por voz.");
            }
        }
        catch (InvalidOperationException exception)
        {
            AddLog(exception.Message);
        }
        catch (Exception)
        {
            AddLog("Não foi possível ativar o microfone e o alto-falante. Verifique os dispositivos de áudio do Windows.");
        }

        RefreshActionButtons();
    }

    private async void CampaignAudioModeButton_Click(object sender, RoutedEventArgs e)
    {
        if (DialListGrid.SelectedItem is not DialListItem item)
        {
            return;
        }

        try
        {
            await _campaignDialer.SetLiveVoiceAsync(item, enabled: false);
        }
        catch (Exception)
        {
            AddLog("Não foi possível retornar ao áudio da URA.");
        }

        RefreshActionButtons();
    }

    private void DialListGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        RefreshActionButtons();
    }

    private void ClearQuickDtmfButton_Click(object sender, RoutedEventArgs e)
    {
        _quickDigits = string.Empty;
        QuickDtmfDisplay.Text = "—";
    }

    private void InitializeAudioDeviceControls()
    {
        _isInitializingAudioDevices = true;
        try
        {
            try
            {
                foreach (var device in LiveAudioDevices.GetPlaybackDevices())
                {
                    _audioOutputDevices.Add(device);
                }
            }
            catch (Exception exception)
            {
                AddLog($"Não foi possível enumerar as saídas de áudio: {exception.Message}");
            }

            if (_audioOutputDevices.Count == 0)
            {
                _audioOutputDevices.Add(new AudioDeviceOption(-1, "Padrão do Windows"));
            }

            try
            {
                foreach (var device in LiveAudioDevices.GetMicrophoneDevices())
                {
                    _microphoneDevices.Add(device);
                }
            }
            catch (Exception exception)
            {
                AddLog($"Não foi possível enumerar os microfones: {exception.Message}");
            }

            if (_microphoneDevices.Count == 0)
            {
                _microphoneDevices.Add(new AudioDeviceOption(null, "Nenhum microfone encontrado"));
            }

            AudioOutputComboBox.ItemsSource = _audioOutputDevices;
            AudioOutputComboBox.SelectedItem = _audioOutputDevices.FirstOrDefault(device => device.DeviceNumber == -1);
            MicrophoneComboBox.ItemsSource = _microphoneDevices;
            MicrophoneComboBox.SelectedItem = _microphoneDevices.FirstOrDefault(device => device.DeviceNumber == -1)
                ?? _microphoneDevices[0];
            UpdateAudioPlaybackToggle();
        }
        finally
        {
            _isInitializingAudioDevices = false;
        }

        var outputDeviceNumber = (AudioOutputComboBox.SelectedItem as AudioDeviceOption)?.DeviceNumber ?? -1;
        var microphoneDeviceNumber = (MicrophoneComboBox.SelectedItem as AudioDeviceOption)?.DeviceNumber;
        _sipEngine.ConfigureAudioDevices(outputDeviceNumber, microphoneDeviceNumber);
    }

    private void AudioDeviceComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializingAudioDevices ||
            AudioOutputComboBox.SelectedItem is not AudioDeviceOption outputDevice ||
            MicrophoneComboBox.SelectedItem is not AudioDeviceOption microphoneDevice)
        {
            return;
        }

        _sipEngine.ConfigureAudioDevices(outputDevice.DeviceNumber ?? -1, microphoneDevice.DeviceNumber);
        AddLog(
            $"Dispositivos de áudio selecionados: saída \"{outputDevice.Name}\"; " +
            $"microfone \"{microphoneDevice.Name}\".");
    }

    private void CallAudioToggleButton_Click(object sender, RoutedEventArgs e)
    {
        var enabled = !_callAudioPlaybackEnabled;
        try
        {
            _sipEngine.SetCallAudioPlaybackEnabled(enabled);
            _callAudioPlaybackEnabled = enabled;
            UpdateAudioPlaybackToggle();
            AddLog(enabled
                ? "Escuta da chamada ativada."
                : "Áudio recebido silenciado; chamadas permanecem ativas.");
        }
        catch (Exception exception)
        {
            AddLog($"Não foi possível alterar a escuta da chamada: {exception.Message}");
        }
    }

    private void UpdateAudioPlaybackToggle()
    {
        CallAudioToggleButton.Content = _callAudioPlaybackEnabled
            ? "SILENCIAR ÁUDIO"
            : "ESCUTAR CHAMADA";
    }

    private void LogScrollViewer_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (e.ExtentHeightChange > 0)
        {
            LogScrollViewer.ScrollToEnd();
        }
    }

    private void UpdateStatus(string status)
    {
        StatusText.Text = status switch
        {
            "Conectado" => "CONECTADO",
            "Registrando" => "REGISTRANDO",
            "Erro" => "ERRO",
            _ => "DESCONECTADO"
        };
        StatusIndicator.Foreground = status switch
        {
            "Conectado" => (System.Windows.Media.Brush)FindResource("HudAccentBrush"),
            "Registrando" => (System.Windows.Media.Brush)FindResource("HudMutedBrush"),
            "Erro" => (System.Windows.Media.Brush)FindResource("HudAccentBrush"),
            _ => (System.Windows.Media.Brush)FindResource("HudMutedBrush")
        };
        RegisterButton.Content = status is "Conectado" or "Registrando" ? "■ DESCONECTAR" : "▸ REGISTRAR";
        RegisterButton.IsEnabled = _licenseValid;
        RefreshActionButtons();
    }

    private void UpdateCampaignState(string state)
    {
        PauseQueueButton.Content = state == "Pausada" ? "RETOMAR" : "PAUSAR / RETOMAR";
        var running = state is "Em execução" or "Pausada";
        StartQueueButton.IsEnabled = _licenseValid && !running && StatusText.Text == "CONECTADO" && _dialItems.Any(item => item.Status == "Pendente");
        PauseQueueButton.IsEnabled = running;
        StopQueueButton.IsEnabled = running;
        ImportListButton.IsEnabled = !running;
        ClearListButton.IsEnabled = !running && _dialItems.Count > 0;
        ExportButton.IsEnabled = _dialItems.Count > 0;
    }

    private void RefreshActionButtons()
    {
        var online = _licenseValid && StatusText.Text == "CONECTADO";
        var running = _isCampaignRunning || _campaignDialer.IsRunning;
        StartQueueButton.IsEnabled = online && !running && _dialItems.Any(item => item.Status == "Pendente");
        PauseQueueButton.IsEnabled = running;
        StopQueueButton.IsEnabled = running;
        ImportListButton.IsEnabled = !running;
        ClearListButton.IsEnabled = !running && _dialItems.Count > 0;
        ExportButton.IsEnabled = _dialItems.Count > 0;
        QuickDialButton.IsEnabled = online && !_quickCallActive && !running && _quickAudioPcm is { Length: > 0 };
        QuickHangupButton.IsEnabled = _quickCallActive;
        var quickLiveVoice = _sipEngine.IsLiveVoiceEnabled(QuickCallContext);
        QuickLiveVoiceButton.IsEnabled = _quickCallActive && !quickLiveVoice && !running;
        QuickAudioModeButton.IsEnabled = _quickCallActive && quickLiveVoice;
        if (DialListGrid.SelectedItem is DialListItem selectedItem)
        {
            var selectedCallActive = selectedItem.Status == "Discando";
            var selectedLiveVoice = _campaignDialer.IsLiveVoiceEnabled(selectedItem);
            CampaignLiveVoiceButton.IsEnabled = selectedCallActive && !selectedLiveVoice;
            CampaignAudioModeButton.IsEnabled = selectedLiveVoice;
        }
        else
        {
            CampaignLiveVoiceButton.IsEnabled = false;
            CampaignAudioModeButton.IsEnabled = false;
        }

        RegisterButton.IsEnabled = _licenseValid;
    }

    private void UpdateProgressDisplay()
    {
        var total = _dialItems.Count;
        var dialed = _dialItems.Count(item => item.Status != "Pendente");
        var answered = _dialItems.Count(item => item.Status == "Atendido");
        ProgressText.Text = $"TOTAL: {total}  ·  DISCADOS: {dialed}  ·  ATENDIDOS: {answered}";
    }

    private void UpdateLicenseStatus(LicenseResponse response)
    {
        _licenseValid = response.Valid;
        if (response.Valid)
        {
            var expiry = response.ExpiresAt is { } expiresAt
                ? $"VÁLIDA ATÉ {expiresAt.ToLocalTime():dd/MM/yyyy HH:mm}"
                : "VÁLIDA · SEM EXPIRAÇÃO";
            LicenseStatusText.Text = $"■ {expiry}";
            LicenseStatusText.Foreground = (System.Windows.Media.Brush)FindResource("HudAccentBrush");
        }
        else
        {
            LicenseStatusText.Text = $"■ BLOQUEADA · {response.Message}";
            LicenseStatusText.Foreground = (System.Windows.Media.Brush)FindResource("HudAccentBrush");
        }
    }

    private async Task MonitorLicenseAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(30));
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken))
            {
                var response = await _licenseService.VerifyAsync(_licenseKey, _hwid, cancellationToken);
                await Dispatcher.InvokeAsync(() => ApplyPeriodicLicenseResult(response));
                if (!response.Valid)
                {
                    return;
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    private void ApplyPeriodicLicenseResult(LicenseResponse response)
    {
        var wasValid = _licenseValid;
        UpdateLicenseStatus(response);
        if (wasValid && !response.Valid)
        {
            _campaignDialer.Stop();
            _sipEngine.EndCall();
            _sipEngine.StopRegistration();
            AddLog($"Licença invalidada durante a sessão: {response.Message}");
            MessageBox.Show(this, response.Message, "Acesso à licença interrompido", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        RefreshActionButtons();
    }

    private async Task<(string Path, byte[] Pcm)?> SelectAndConvertAudioAsync(string title)
    {
        var dialog = new OpenFileDialog
        {
            Title = title,
            Filter = "Áudio WAV ou MP3 (*.wav;*.mp3)|*.wav;*.mp3",
            CheckFileExists = true,
            Multiselect = false
        };
        if (dialog.ShowDialog(this) != true)
        {
            return null;
        }

        try
        {
            var pcm = await Task.Run(() => _audioConverter.ConvertToPcm8KhzMono(dialog.FileName));
            return (dialog.FileName, pcm);
        }
        catch (Exception)
        {
            AddLog("Não foi possível carregar o áudio. Confira se o arquivo WAV ou MP3 é válido.");
            MessageBox.Show(this, "Não foi possível carregar o áudio. Confira se o arquivo WAV ou MP3 é válido.",
                "Erro ao carregar áudio", MessageBoxButton.OK, MessageBoxImage.Error);
            return null;
        }
    }

    private SipConfig CreateSipConfig(int? parsedPort = null) => new()
    {
        Usuario = UsernameTextBox.Text.Trim(),
        Senha = PasswordInput.Password,
        SipProxy = SipProxyTextBox.Text.Trim(),
        Porta = parsedPort ?? (int.TryParse(PortTextBox.Text, out var port) ? port : 5060),
        OutboundProxy = string.IsNullOrWhiteSpace(OutboundProxyTextBox.Text)
            ? null
            : OutboundProxyTextBox.Text.Trim()
    };

    private void AddLog(string message)
    {
        _sessionLogs.Add($"[{DateTime.Now:HH:mm:ss}] {message}");
        while (_sessionLogs.Count > 500)
        {
            _sessionLogs.RemoveAt(0);
        }
    }

    private static string CsvField(string value) => $"\"{value.Replace("\"", "\"\"")}\"";
}
