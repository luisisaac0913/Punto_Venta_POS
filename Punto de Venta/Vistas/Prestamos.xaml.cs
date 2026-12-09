using Punto_de_Venta.Datos;
using Punto_de_Venta.Modelos;
using Punto_de_Venta.Servicios;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;

using Punto_de_Venta.Vistas;

namespace Punto_de_Venta
{
    public partial class Prestamos : UserControl, ILimpiarSeleccion, IManejadorEscape
    {
        private readonly DispatcherTimer _clockTimer;
        private Deudor? _selectedDebtor;
        private bool _loadFailed;
        private bool _successStatusVisible;
        private Dictionary<string, decimal> _preciosCatalogo = new(StringComparer.OrdinalIgnoreCase);
        private string _currentFilter = "All"; 

        public ObservableCollection<Deudor> Debtors { get; } = [];
        public ICollectionView DebtorsView { get; }
        public Prestamos()
        {
            InitializeComponent();
            Language = XmlLanguage.GetLanguage("es-MX");
            DebtorsView = CollectionViewSource.GetDefaultView(Debtors);
            DebtorsView.Filter = MatchesSearch;
            DataContext = this;
            CargarDeudoresDesdeBaseDatos();
            try
            {
                foreach (var prod in ProductoDB.Load())
                {
                    if (!string.IsNullOrWhiteSpace(prod.Nombre))
                    {
                        _preciosCatalogo[prod.Nombre.Trim()] = prod.Precio;
                    }
                }
            }
            catch { }
            UpdateDashboardKPIs();
            SetNextId();
            UpdateSelectionButtons();
            _clockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _clockTimer.Tick += (_, _) => ClockText.Text = DateTime.Now.ToString("h:mm tt", CultureInfo.GetCultureInfo("en-US"));
            _clockTimer.Start();
            this.PreviewGotKeyboardFocus += Prestamos_PreviewGotKeyboardFocus;
            Unloaded += (_, _) => _clockTimer.Stop();
        }
        private void CargarDeudoresDesdeBaseDatos()
        {
            try
            {
                Debtors.Clear();
                foreach (var debtor in PrestamoDB.Load())
                {
                    Debtors.Add(debtor);
                }
                try { _preciosCatalogo.Clear(); foreach (var prod in ProductoDB.Load()) { if (!string.IsNullOrWhiteSpace(prod.Nombre)) _preciosCatalogo[prod.Nombre.Trim()] = prod.Precio; } } catch { }
                _loadFailed = false;
            }
            catch (Exception exception)
            {
                _loadFailed = true;
                ToastNotification.Show($"Error al cargar la libreta: {exception.Message}", ToastType.Error);
            }
        }
        private bool _primeraVisibilidad = true;

        public void RecargarDesdeBD()
        {
            CargarDeudoresDesdeBaseDatos();
            UpdateDashboardKPIs();
            SetNextId();
            DebtorsView.Refresh();
        }

        private void UserControl_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if ((bool)e.NewValue)
            {
                bool recargar = !_primeraVisibilidad;
                _primeraVisibilidad = false;

                this.Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
                {
                    if (!IsVisible) return;
                    if (recargar)
                    {
                        RecargarDesdeBD();
                    }
                    this.Focus();
                    FocusSearch();
                    Keyboard.Focus(this);
                }));
            }
        }
        private void Grid_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            FocusSearch();
        }
        private void UserControl_Loaded(object sender, RoutedEventArgs e)
        {
            if (_clockTimer != null && !_clockTimer.IsEnabled)
            {
                _clockTimer.Start();
            }
            FocusSearch();
        }

        public bool TieneModalActivo => HistorialOverlay != null && HistorialOverlay.Visibility == Visibility.Visible;

        public bool ManejarEscape()
        {
            if (HistorialOverlay != null && HistorialOverlay.Visibility == Visibility.Visible)
            {
                HistorialOverlay.Visibility = Visibility.Collapsed;
                FocusSearch();
                return true;
            }
            return false;
        }

        private void Prestamos_PreviewGotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            if (HistorialOverlay != null && HistorialOverlay.Visibility == Visibility.Visible)
            {
                ModalFocusHelper.ProtegerFoco(e, HistorialOverlay);
            }
        }

        private void UserControl_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                if (ManejarEscape())
                {
                    e.Handled = true;
                    return;
                }

                this.Visibility = Visibility.Collapsed;
                if (Application.Current.MainWindow is MainWindow mainWindow)
                {
                    mainWindow.RegresarAlMenu();
                }
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Enter && _successStatusVisible)
            {
                StatusText.Text = string.Empty;
                _successStatusVisible = false;
                e.Handled = true;
            }
        }
        #region Salto Secuencial de Campos con Enter
        private void DebtorField_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;
            else if (sender == DebtorPhoneBox)
            {
                DebtorNameBox.Focus();
                DebtorNameBox.SelectAll();
            }
            else if (sender == DebtorNameBox)
            {
                ConceptBox.Focus();
                ConceptBox.SelectAll();
            }
            else if (sender == ConceptBox)
            {
                AmountBox.Focus();
                AmountBox.SelectAll();
            }
            else if (sender == AmountBox)
            {
                AddButton_Click(this, new RoutedEventArgs());
            }

            e.Handled = true;
        }
        private void PaymentAmountBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                ApplyPayment();
                e.Handled = true;
            }
        }
        #endregion
        #region Busqueda y Filtros
        private void FocusSearch()
        {
            Application.Current.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, new Action(() =>
            {
                if (DebtorPhoneBox != null)
                {
                    this.Focus();
                    DebtorPhoneBox.Focus();
                    Keyboard.Focus(DebtorPhoneBox);
                }
            }));
        }
        private void FilterDebtors_Click(object sender, RoutedEventArgs e)
        {
            if (sender is RadioButton rb && rb.Tag is string filterTag)
            {
                _currentFilter = filterTag;
                DebtorsView.Refresh();
            }
        }
        private bool MatchesSearch(object item)
        {
            if (item is not Deudor debtor) return false;

            if (_currentFilter == "Pending" && debtor.SaldoRestante <= 0) return false;
            if (_currentFilter == "Settled" && debtor.SaldoRestante > 0) return false;

            var query = SearchBox.Text.Trim();
            return query.Length == 0 ||
                   debtor.Id.ToString(CultureInfo.InvariantCulture).Contains(query, StringComparison.OrdinalIgnoreCase) ||
                   debtor.Nombre.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                   debtor.Telefono.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                   debtor.Concepto.Contains(query, StringComparison.OrdinalIgnoreCase);
        }
        private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            SearchPlaceholder.Visibility = string.IsNullOrEmpty(SearchBox.Text) ? Visibility.Visible : Visibility.Collapsed;
            DebtorsView.Refresh();
        }
        #endregion
        private void DebtorGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            _selectedDebtor = DebtorGrid.SelectedItem as Deudor;
            UpdateSelectionButtons();
            StatusText.Text = string.Empty;
            _successStatusVisible = false;

            if (_selectedDebtor is null)
            {
                ClearForm();
                SetNextId();
                return;
            }

            DebtorIdBox.Text = _selectedDebtor.Id.ToString(CultureInfo.InvariantCulture);
            DebtorNameBox.Text = _selectedDebtor.Nombre;
            DebtorPhoneBox.Text = _selectedDebtor.Telefono;
            ConceptBox.Text = _selectedDebtor.Concepto;
            AmountBox.Text = _selectedDebtor.MontoOriginal.ToString("0.00", CultureInfo.InvariantCulture);
            CreditLimitBox.Text = _selectedDebtor.LimiteCredito > 0
                ? _selectedDebtor.LimiteCredito.ToString("0.00", CultureInfo.InvariantCulture)
                : string.Empty;
            InterestEnabledCheckBox.IsChecked = _selectedDebtor.TieneInteres;
            InterestValueBox.Text = _selectedDebtor.PorcentajeInteres > 0
                ? _selectedDebtor.PorcentajeInteres.ToString("0.##", CultureInfo.InvariantCulture)
                : string.Empty;
            SeleccionarTipoInteresCombo(_selectedDebtor.TipoInteres);
            SeleccionarFrecuenciaInteresCombo(_selectedDebtor.FrecuenciaInteres);
            ActualizarVistaInteres();
            PaymentAmountBox.Clear();
        }
        private void AddButton_Click(object sender, RoutedEventArgs e)
        {
            if (!CanWrite() || !TryReadLoanForm(out var name, out var concept, out var amount, out var limiteCredito, out var tieneInteres, out var valorInteres, out var tipoInteres))
            {
                return;
            }
            var phone = DebtorPhoneBox.Text.Trim();
            var pendingDebtor = Debtors
                .Where(debtor => string.Equals(debtor.Nombre, name, StringComparison.OrdinalIgnoreCase) && debtor.SaldoRestante > 0)
                .OrderByDescending(debtor => debtor.Id)
                .FirstOrDefault();
            if (pendingDebtor is not null)
            {
                var updatedDebtor = CopyDebtor(pendingDebtor);
                if (limiteCredito > 0m)
                {
                    updatedDebtor.LimiteCredito = limiteCredito;
                }
                if (updatedDebtor.ExcederiaLimite(amount))
                {
                    var culture = CultureInfo.GetCultureInfo("es-MX");
                    ShowStatus($"El monto excede el limite de credito de {updatedDebtor.LimiteCredito.ToString("C2", culture)} (saldo actual: {updatedDebtor.SaldoRestante.ToString("C2", culture)}).", false);
                    AmountBox.Focus();
                    return;
                }
                updatedDebtor.MontoOriginal += amount;
                updatedDebtor.Concepto = CombineConcepts(updatedDebtor.Concepto, concept);
                if (tieneInteres)
                {
                    string nuevaFrec = ObtenerFrecuenciaInteresSeleccionada();
                    if (updatedDebtor.TieneInteres &&
                        (!string.Equals(updatedDebtor.FrecuenciaInteres, nuevaFrec, StringComparison.OrdinalIgnoreCase) ||
                         !string.Equals(updatedDebtor.TipoInteres, tipoInteres, StringComparison.OrdinalIgnoreCase) ||
                         updatedDebtor.PorcentajeInteres != valorInteres))
                    {
                        updatedDebtor.ConsolidarInteresYReiniciarPeriodo();
                    }
                    else if (!updatedDebtor.TieneInteres)
                    {
                        updatedDebtor.FechaInicioInteres = DateTime.Now;
                    }
                    updatedDebtor.TieneInteres = true;
                    updatedDebtor.PorcentajeInteres = valorInteres;
                    updatedDebtor.TipoInteres = tipoInteres;
                    updatedDebtor.FrecuenciaInteres = nuevaFrec;
                }
                if (!string.IsNullOrWhiteSpace(phone))
                {
                    updatedDebtor.Telefono = phone;
                }
                if (!TrySave(new[] { updatedDebtor }))
                {
                    return;
                }
                App.Telemetry?.TrackFeature("fiado_usado");
                ReplaceDebtor(pendingDebtor, updatedDebtor);
                ClearSearchAndSelect(updatedDebtor);
                UpdateDashboardKPIs();
                ShowStatus("Monto sumado a la cuenta existente del cliente.", true);
                return;
            }

            if (!LicenciaService.EsPremium() && Debtors.Count >= 5)
            {
                LicenciaService.MostrarMensajePremium("Limite de 5 prestamos");
                return;
            }

            if (limiteCredito > 0m && amount > limiteCredito)
            {
                var culture = CultureInfo.GetCultureInfo("es-MX");
                ShowStatus($"La deuda inicial ({amount.ToString("C2", culture)}) supera el limite de credito ({limiteCredito.ToString("C2", culture)}).", false);
                AmountBox.Focus();
                return;
            }

            var newDebtor = new Deudor
            {
                Id = 0,
                Nombre = name,
                Telefono = phone,
                Concepto = concept,
                MontoOriginal = amount,
                TotalAbonado = 0,
                LimiteCredito = limiteCredito,
                TieneInteres = tieneInteres,
                PorcentajeInteres = valorInteres,
                TipoInteres = tipoInteres,
                FrecuenciaInteres = ObtenerFrecuenciaInteresSeleccionada(),
                FechaInicioInteres = DateTime.Now
            };
            if (!TrySave(new[] { newDebtor }))
            {
                return;
            }
            App.Telemetry?.TrackFeature("fiado_usado");
            DebtorPhoneBox.Focus();
            DebtorPhoneBox.SelectAll();
            Debtors.Add(newDebtor);
            ClearSearchAndSelect(newDebtor);
            UpdateDashboardKPIs();
            SetNextId();
            ShowStatus("Prestamo añadido.", true);
        }
        private void DeleteButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (!CanWrite() || _selectedDebtor is null)
                {
                    return;
                }
                var debtorToDelete = _selectedDebtor;
                DebtorGrid.SelectedItem = null;
                _selectedDebtor = null;
                using (var conn = DatabaseHelper.GetConnection())
                using (var tr = conn.BeginTransaction())
                {
                    try
                    {
                        using (var cmdAbonos = conn.CreateCommand())
                        {
                            cmdAbonos.Transaction = tr;
                            cmdAbonos.CommandText = "DELETE FROM Abonos WHERE DeudorId = @id;";
                            cmdAbonos.Parameters.AddWithValue("@id", debtorToDelete.Id);
                            cmdAbonos.ExecuteNonQuery();
                        }
                        using (var cmdDeudor = conn.CreateCommand())
                        {
                            cmdDeudor.Transaction = tr;
                            cmdDeudor.CommandText = "DELETE FROM Deudores WHERE Id = @id;";
                            cmdDeudor.Parameters.AddWithValue("@id", debtorToDelete.Id);
                            cmdDeudor.ExecuteNonQuery();
                        }
                        tr.Commit();
                    }
                    catch (Exception exDb)
                    {
                        tr.Rollback();
                        ToastNotification.Show($"Error al eliminar en base de datos: {exDb.Message}", ToastType.Error);
                        return;
                    }
                }
                Debtors.Remove(debtorToDelete);
                ClearForm();
                SetNextId();
                UpdateSelectionButtons();
                UpdateDashboardKPIs();
                ToastNotification.Show("Registro de deudor eliminado correctamente.", ToastType.Success);
            }
            catch (Exception ex)
            {
                ToastNotification.Show($"Error inesperado: {ex.Message}", ToastType.Error);
            }
        }
        private void ModifyButton_Click(object sender, RoutedEventArgs e)
        {
            if (!CanWrite() || _selectedDebtor is null || !TryReadLoanForm(out var name, out var concept, out var amount, out var limiteCredito, out var tieneInteres, out var valorInteres, out var tipoInteres))
            {
                return;
            }
            if (amount < _selectedDebtor.TotalAbonado)
            {
                ShowStatus("La deuda original no puede ser menor que el total abonado.", false);
                AmountBox.Focus();
                return;
            }
            var oldDebtor = _selectedDebtor;
            var updatedDebtor = CopyDebtor(oldDebtor);
            updatedDebtor.Nombre = name;
            updatedDebtor.Telefono = DebtorPhoneBox.Text.Trim();
            updatedDebtor.Concepto = concept;
            updatedDebtor.MontoOriginal = amount;
            updatedDebtor.LimiteCredito = limiteCredito;
            string nuevaFrecuencia = ObtenerFrecuenciaInteresSeleccionada();
            if (!tieneInteres)
            {
                updatedDebtor.InteresAcumulado = 0m;
            }
            else if (!oldDebtor.TieneInteres)
            {
                updatedDebtor.InteresAcumulado = 0m;
                updatedDebtor.FechaInicioInteres = DateTime.Now;
            }
            else if (!string.Equals(oldDebtor.FrecuenciaInteres, nuevaFrecuencia, StringComparison.OrdinalIgnoreCase) ||
                     !string.Equals(oldDebtor.TipoInteres, tipoInteres, StringComparison.OrdinalIgnoreCase) ||
                     oldDebtor.PorcentajeInteres != valorInteres)
            {
                updatedDebtor.ConsolidarInteresYReiniciarPeriodo();
            }
            updatedDebtor.TieneInteres = tieneInteres;
            updatedDebtor.PorcentajeInteres = valorInteres;
            updatedDebtor.TipoInteres = tipoInteres;
            updatedDebtor.FrecuenciaInteres = nuevaFrecuencia;
            if (!TrySave(new[] { updatedDebtor }))
            {
                return;
            }
            ReplaceDebtor(oldDebtor, updatedDebtor);
            if (DebtorsView.Contains(updatedDebtor))
            {
                SelectDebtor(updatedDebtor);
            }
            UpdateDashboardKPIs();
            ShowStatus("Prestamo modificado.", true);
        }
        #region Operaciones de Pago
        private void PayButton_Click(object sender, RoutedEventArgs e) => ApplyPayment();

        private void LiquidateButton_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedDebtor != null && _selectedDebtor.SaldoRestante > 0)
            {
                PaymentAmountBox.Text = _selectedDebtor.SaldoRestante.ToString(CultureInfo.InvariantCulture);
                ApplyPayment();
            }
        }

        private void ApplyPayment()
        {
            if (!CanWrite() || _selectedDebtor is null)
            {
                ShowStatus("Selecciona un cliente antes de registrar un abono.", false);
                return;
            }
            if (_selectedDebtor.SaldoRestante <= 0)
            {
                ShowStatus("Este prestamo ya esta completamente saldado.", false);
                return;
            }
            var turnoActual = TurnoCajaManager.ObtenerTurnoActivo();
            if (turnoActual == null)
            {
                ShowStatus("Debes abrir turno de caja (ingresar un fondo) para recibir abonos.", false);
                PaymentAmountBox.Focus();
                return;
            }
            var culture = CultureInfo.GetCultureInfo("es-MX");
            var paymentText = PaymentAmountBox.Text.Trim();
            if (!TryParseAmount(paymentText, out var payment) || payment <= 0)
            {
                ShowStatus("Introduce un monto de abono valido y mayor a $0.00.", false);
                PaymentAmountBox.Focus();
                return;
            }
            if (payment > _selectedDebtor.SaldoRestante)
            {
                ShowStatus($"El abono ({payment.ToString("C2", culture)}) no puede superar la deuda restante ({_selectedDebtor.SaldoRestante.ToString("C2", culture)}).", false);
                PaymentAmountBox.Focus();
                return;
            }
            var oldDebtor = _selectedDebtor;
            var updatedDebtor = CopyDebtor(oldDebtor);
            var nuevoAbono = new Abono
            {
                Id = 0,
                DeudorId = updatedDebtor.Id,
                Fecha = DateTime.Now,
                Monto = payment
            };
            updatedDebtor.Abonos.Insert(0, nuevoAbono);
            updatedDebtor.TotalAbonado += payment;
            try
            {
                bool esEfectivo = RbAbonoEfectivo?.IsChecked != false;
                string metodoTexto = esEfectivo ? "efectivo" : (RbAbonoTarjeta?.IsChecked == true ? "tarjeta" : "transferencia");
                string tipoMov = esEfectivo ? "Entrada" : "Abono";
                bool esTarjeta = RbAbonoTarjeta?.IsChecked == true;
                string metodoPagoVenta = esEfectivo ? "Efectivo" : (esTarjeta ? "Tarjeta" : "Transferencia");

                var ventaAbono = new Venta
                {
                    Id = 0,
                    FechaHora = DateTime.Now,
                    Total = payment,
                    PagoCon = payment,
                    Cambio = 0m,
                    Estado = "Abono",
                    MetodoPago = metodoPagoVenta,
                    PagoEfectivo = esEfectivo ? payment : 0m,
                    PagoTarjeta = esTarjeta ? payment : 0m,
                    PagoTransferencia = (!esEfectivo && !esTarjeta) ? payment : 0m,
                    Productos = [new DetalleVenta { Id = 0, ProductoId = 0, VentaId = 0, Nombre = $"Abono de {updatedDebtor.Nombre}", Cantidad = 1m, Costo = 0m, Ganancia = 0m, Precio = payment, Categoria = "Abono" }]
                };

                PrestamoDB.RegistrarAbonoAtomico(
                    new[] { updatedDebtor },
                    tipoMov,
                    payment,
                    $"Abono de {updatedDebtor.Nombre} de {payment.ToString("C2", culture)} en {metodoTexto}",
                    ventaAbono);
                App.Telemetry?.TrackFeature("fiado_usado");
                ReplaceDebtor(oldDebtor, updatedDebtor);
                SelectDebtor(updatedDebtor);
                UpdateDashboardKPIs();
                UpdateSelectionButtons();
                PaymentAmountBox.Clear();
                var mensaje = updatedDebtor.SaldoRestante == 0
                    ? $"Deuda liquidada ({payment.ToString("C2", culture)} en {metodoTexto})."
                    : $"Abono de {payment.ToString("C2", culture)} en {metodoTexto} registrado.";

                ShowStatus(mensaje, true);
            }
            catch (Exception ex)
            {
                Debtors.Clear();
                foreach (var d in PrestamoDB.Load()) Debtors.Add(d);
                DebtorsView.Refresh();
                ToastNotification.Show($"Error critico al procesar abono: {ex.Message}", ToastType.Error);
            }
        }
        #endregion

        #region Recordatorios WhatsApp
        private void WhatsAppButton_Click(object sender, RoutedEventArgs e)
        {
            if (!LicenciaService.EsPremium())
            {
                LicenciaService.MostrarMensajePremium("Cobranza por WhatsApp");
                return;
            }

            if (_selectedDebtor == null) return;
            var telefono = DebtorPhoneBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(telefono))
            {
                ShowStatus("Ingresa el numero celular del cliente (10 digitos).", false);
                DebtorPhoneBox.Focus();
                return;
            }
            var digitos = new string(telefono.Where(char.IsDigit).ToArray());
            if (digitos.Length == 10)
            {
                digitos = "52" + digitos;
            }
            if (digitos.Length < 10)
            {
                ShowStatus("El numero celular no es valido.", false);
                DebtorPhoneBox.Focus();
                return;
            }
            var config = AppConfig.Load();
            var mensaje = FormatearMensajeWhatsApp(_selectedDebtor, config);
            var url = $"https://web.whatsapp.com/send?phone={digitos}&text={Uri.EscapeDataString(mensaje)}";
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = url,
                    UseShellExecute = true
                });
                ToastNotification.Show($"Abriendo WhatsApp para {_selectedDebtor.Nombre}", ToastType.Success);
            }
            catch (Exception ex)
            {
                ToastNotification.Show($"No se pudo abrir el navegador: {ex.Message}", ToastType.Error);
            }
        }
        public static string FormatearMensajeWhatsApp(Deudor deudor, AppConfig config)
        {
            var culture = CultureInfo.GetCultureInfo("es-MX");
            string plantilla = !string.IsNullOrWhiteSpace(config.MensajeWhatsAppRecordatorio)
                ? config.MensajeWhatsAppRecordatorio
                : "Hola {CLIENTE}, te recordamos de {NEGOCIO} que tienes un saldo pendiente de {SALDO} por concepto de: {CONCEPTO}. ¡Agradecemos tu pronto pago!";

            var items = (deudor.Concepto ?? string.Empty)
                .Split(new[] { ';', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Trim())
                .Where(x => x.Length > 0)
                .ToList();

            string lista = items.Count > 0
                ? string.Join("\n", items.Select(i => $"• {i}"))
                : "• Sin detalle registrado";

            string ultimoAbono = deudor.Abonos != null && deudor.Abonos.Count > 0
                ? $"{deudor.Abonos[0].Monto.ToString("C2", culture)} ({deudor.Abonos[0].Fecha:dd/MM/yyyy})"
                : "Sin abonos aun";

            return plantilla
                .Replace("{CLIENTE}", deudor.Nombre ?? string.Empty)
                .Replace("{NEGOCIO}", config.NombreNegocio ?? string.Empty)
                .Replace("{SALDO}", deudor.SaldoRestante.ToString("C2", culture))
                .Replace("{CONCEPTO}", deudor.Concepto ?? string.Empty)
                .Replace("{LISTA}", lista)
                .Replace("{FECHA}", DateTime.Now.ToString("dd/MM/yyyy", culture))
                .Replace("{HORA}", DateTime.Now.ToString("hh:mm tt", culture))
                .Replace("{ORIGINAL}", deudor.MontoOriginal.ToString("C2", culture))
                .Replace("{ABONADO}", deudor.TotalAbonado.ToString("C2", culture))
                .Replace("{INTERES}", deudor.InteresCalculado.ToString("C2", culture))
                .Replace("{ULTIMO_ABONO}", ultimoAbono);
        }
        #endregion

        #region Historial y Estado de Cuenta
        private void ViewHistoryButton_Click(object sender, RoutedEventArgs e) => MostrarHistorial();
        private void DebtorGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e) => MostrarHistorial();
        private void MostrarHistorial()
        {
            if (_selectedDebtor is null) return;
            var culture = CultureInfo.GetCultureInfo("es-MX");
            HistoryClientName.Text = $"Estado de Cuenta: {_selectedDebtor.Nombre}";
            HistorySummaryText.Text = $"Original: {_selectedDebtor.MontoOriginal.ToString("C2", culture)} | Total Abonado: {_selectedDebtor.TotalAbonado.ToString("C2", culture)} | Pendiente: {_selectedDebtor.SaldoRestante.ToString("C2", culture)}";
            HistoryMontoTotalText.Text = _selectedDebtor.SaldoRestante.ToString("C2", culture);
            AbonosListControl.ItemsSource = _selectedDebtor.Abonos;
            NoAbonosMessage.Visibility = _selectedDebtor.Abonos.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            ConstruirVistaDeudas(_selectedDebtor);
            ActivarTabDeudas();
            HistorialOverlay.Visibility = Visibility.Visible;
            HistorialOverlay.Focus();
        }
        private void PrintStatementButton_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedDebtor == null) return;
            var config = AppConfig.Load();
            if (!TicketService.EsImpresoraConfiguradaValida(config.ImpresoraSeleccionada))
            {
                ToastNotification.Show("No hay impresora configurada en Ajustes.", ToastType.Warning);
                return;
            }
            try
            {
                var sb = new StringBuilder();
                int ancho = config.AnchoTicketCaracteres > 0 ? config.AnchoTicketCaracteres : 32;
                var culture = CultureInfo.GetCultureInfo("es-MX");
                sb.AppendLine(TicketService.CentrarTexto(config.NombreNegocio ?? "NEGOCIO", ancho));
                sb.AppendLine(TicketService.CentrarTexto("ESTADO DE CUENTA", ancho));
                sb.AppendLine(new string('-', ancho));
                sb.AppendLine($"Cliente: {_selectedDebtor.Nombre}");
                sb.AppendLine($"Fecha: {DateTime.Now:dd/MM/yyyy hh:mm tt}");
                sb.AppendLine(new string('-', ancho));
                sb.AppendLine($"Monto Original: {_selectedDebtor.MontoOriginal.ToString("C2", culture)}");
                sb.AppendLine($"Total Abonado:  {_selectedDebtor.TotalAbonado.ToString("C2", culture)}");
                sb.AppendLine(new string('-', ancho));
                sb.AppendLine(TicketService.AlinearDerecha($"SALDO PENDIENTE: {_selectedDebtor.SaldoRestante.ToString("C2", culture)}", ancho));
                sb.AppendLine(new string('-', ancho));
                if (_selectedDebtor.Abonos.Count > 0)
                {
                    sb.AppendLine(TicketService.CentrarTexto("ULTIMOS ABONOS", ancho));
                    foreach (var abono in _selectedDebtor.Abonos.Take(3))
                    {
                        string fechaAbono = abono.Fecha.ToString("dd/MM/yy");
                        string montoAbono = abono.Monto.ToString("C2", culture);
                        int espacios = ancho - fechaAbono.Length - montoAbono.Length;
                        sb.AppendLine($"{fechaAbono}{new string(' ', Math.Max(1, espacios))}{montoAbono}");
                    }
                    sb.AppendLine(new string('-', ancho));
                }
                sb.AppendLine(TicketService.CentrarTexto("Guarde este recibo.", ancho));
                sb.AppendLine("\n\n");
                bool impreso = TicketService.ImprimirTextoFisico(config.ImpresoraSeleccionada, sb.ToString(), out string errorImp);
                if (impreso)
                    ToastNotification.Show("Estado de cuenta enviado a imprimir.", ToastType.Success);
                else
                    ToastNotification.Show(string.IsNullOrWhiteSpace(errorImp) ? "No se pudo conectar a la impresora." : $"Error al imprimir: {errorImp}", ToastType.Error);
            }
            catch (Exception ex)
            {
                ToastNotification.Show($"Error al imprimir: {ex.Message}", ToastType.Error);
            }
        }

        private void ConstruirVistaDeudas(Deudor deudor)
        {
            DeudasContainerPanel.Children.Clear();
            var culture = CultureInfo.GetCultureInfo("es-MX");
            var bloques = (deudor.Concepto ?? string.Empty).Split(new[] { '|', ';' }, StringSplitOptions.RemoveEmptyEntries);
            if (bloques.Length == 0)
            {
                DeudasContainerPanel.Children.Add(new TextBlock
                {
                    Text = "Sin desglose de productos registrado.",
                    FontSize = 13,
                    Foreground = (Brush)FindResource("ThemeMutedForeground"),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 20, 0, 20)
                });
                return;
            }
            foreach (var bloque in bloques)
            {
                var texto = bloque.Trim();
                if (string.IsNullOrEmpty(texto)) continue;
                string fechaTexto = "Registro de Deuda";
                string itemsTexto = texto;
                int idxPuntos = texto.IndexOf(':');
                if (idxPuntos > 0 && idxPuntos <= 22)
                {
                    fechaTexto = $"Fecha: {texto.Substring(0, idxPuntos).Trim()}";
                    itemsTexto = texto.Substring(idxPuntos + 1).Trim();
                }
                var lblFecha = new TextBlock
                {
                    Text = fechaTexto,
                    FontSize = 13,
                    FontWeight = FontWeights.Bold,
                    Foreground = (Brush)FindResource("ThemeTextForeground"),
                    Margin = new Thickness(2, 4, 0, 6)
                };
                DeudasContainerPanel.Children.Add(lblFecha);
                var cardBorder = new Border
                {
                    Background = (Brush)FindResource("ThemeSurfaceBackground"),
                    BorderBrush = (Brush)FindResource("ThemeBorder"),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(12),
                    Padding = new Thickness(14, 10, 14, 10),
                    Margin = new Thickness(0, 0, 0, 12)
                };
                var stackCard = new StackPanel();
                var headerGrid = new Grid { Margin = new Thickness(0, 0, 0, 6) };
                headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(65) });
                headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(80) });
                var hCant = new TextBlock { Text = "Cantidad", FontSize = 12, FontWeight = FontWeights.Bold, Foreground = (Brush)FindResource("ThemeTextForeground") };
                var hProd = new TextBlock { Text = "Producto", FontSize = 12, FontWeight = FontWeights.Bold, Foreground = (Brush)FindResource("ThemeTextForeground"), HorizontalAlignment = HorizontalAlignment.Center };
                var hPrecio = new TextBlock { Text = "Precio", FontSize = 12, FontWeight = FontWeights.Bold, Foreground = (Brush)FindResource("ThemeTextForeground"), HorizontalAlignment = HorizontalAlignment.Right };
                Grid.SetColumn(hCant, 0);
                Grid.SetColumn(hProd, 1);
                Grid.SetColumn(hPrecio, 2);
                headerGrid.Children.Add(hCant);
                headerGrid.Children.Add(hProd);
                headerGrid.Children.Add(hPrecio);
                stackCard.Children.Add(headerGrid);
                var productos = itemsTexto.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
                foreach (var prodRaw in productos)
                {
                    var pTrim = prodRaw.Trim();
                    if (string.IsNullOrEmpty(pTrim)) continue;
                    string cantidadStr = "1";
                    string nombreProd = pTrim;
                    int lastX = pTrim.LastIndexOf(" x", StringComparison.OrdinalIgnoreCase);
                    if (lastX > 0)
                    {
                        var posibleCant = pTrim.Substring(lastX + 2).Trim();
                        if (decimal.TryParse(posibleCant, NumberStyles.Any, CultureInfo.InvariantCulture, out _))
                        {
                            cantidadStr = posibleCant;
                            nombreProd = pTrim.Substring(0, lastX).Trim();
                        }
                    }
                    string precioStr = "-";
                    if (_preciosCatalogo.TryGetValue(nombreProd, out decimal precioUnitario))
                    {
                        precioStr = precioUnitario.ToString("C2", culture);
                    }
                    else if (bloques.Length == 1 && productos.Length == 1 && decimal.TryParse(cantidadStr, NumberStyles.Any, CultureInfo.InvariantCulture, out decimal cantUnica) && cantUnica > 0)
                    {
                        precioStr = (deudor.MontoOriginal / cantUnica).ToString("C2", culture);
                    }
                    var rowGrid = new Grid { Margin = new Thickness(0, 4, 0, 4) };
                    rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(65) });
                    rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(80) });
                    var txtCant = new TextBlock { Text = cantidadStr, FontSize = 13, Foreground = (Brush)FindResource("ThemeTextForeground"), Margin = new Thickness(8, 0, 0, 0) };
                    var txtNombre = new TextBlock { Text = nombreProd, FontSize = 13, Foreground = (Brush)FindResource("ThemeTextForeground"), TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Center };
                    var txtPrecio = new TextBlock { Text = precioStr, FontSize = 13, Foreground = (Brush)FindResource("ThemeTextForeground"), HorizontalAlignment = HorizontalAlignment.Right };
                    Grid.SetColumn(txtCant, 0);
                    Grid.SetColumn(txtNombre, 1);
                    Grid.SetColumn(txtPrecio, 2);
                    rowGrid.Children.Add(txtCant);
                    rowGrid.Children.Add(txtNombre);
                    rowGrid.Children.Add(txtPrecio);
                    stackCard.Children.Add(rowGrid);
                }
                cardBorder.Child = stackCard;
                DeudasContainerPanel.Children.Add(cardBorder);
            }
        }
        private void TabDeudas_Click(object sender, RoutedEventArgs e) => ActivarTabDeudas();
        private void TabAbonos_Click(object sender, RoutedEventArgs e) => ActivarTabAbonos();
        private void ActivarTabDeudas()
        {
            PanelDeudasView.Visibility = Visibility.Visible;
            PanelAbonosView.Visibility = Visibility.Collapsed;
            TabDeudasBtn.SetResourceReference(Control.BackgroundProperty, "ThemeAccent");
            TabDeudasBtn.Foreground = Brushes.White;
            TabAbonosBtn.SetResourceReference(Control.BackgroundProperty, "ThemeSurfaceBackground");
            TabAbonosBtn.SetResourceReference(Control.ForegroundProperty, "ThemeTextForeground");

            if (_selectedDebtor != null)
            {
                HistoryMontoTotalText.Text = _selectedDebtor.SaldoRestante.ToString("C2", CultureInfo.GetCultureInfo("es-MX"));
            }
        }
        private void ActivarTabAbonos()
        {
            PanelDeudasView.Visibility = Visibility.Collapsed;
            PanelAbonosView.Visibility = Visibility.Visible;
            TabAbonosBtn.SetResourceReference(Control.BackgroundProperty, "ThemeAccent");
            TabAbonosBtn.Foreground = Brushes.White;
            TabDeudasBtn.SetResourceReference(Control.BackgroundProperty, "ThemeSurfaceBackground");
            TabDeudasBtn.SetResourceReference(Control.ForegroundProperty, "ThemeTextForeground");
            if (_selectedDebtor != null)
            {
                HistoryMontoTotalText.Text = _selectedDebtor.TotalAbonado.ToString("C2", CultureInfo.GetCultureInfo("es-MX"));
            }
        }
        private void CloseHistory_Click(object sender, RoutedEventArgs e)
        {
            HistorialOverlay.Visibility = Visibility.Collapsed;
        }
        private void HistorialOverlay_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (ReferenceEquals(e.OriginalSource, HistorialOverlay))
            {
                HistorialOverlay.Visibility = Visibility.Collapsed;
            }
        }
        #endregion
        public void LimpiarSeleccion() => ClearSelectionButton_Click(this, new RoutedEventArgs());

        private void ClearSelectionButton_Click(object sender, RoutedEventArgs e)
        {
            DebtorGrid.SelectedItem = null;
            _selectedDebtor = null;
            ClearForm();
            SetNextId();
            UpdateSelectionButtons();
            DebtorPhoneBox.Focus();
        }
        private bool TryReadLoanForm(out string name, out string concept, out decimal amount, out decimal limiteCredito, out bool tieneInteres, out decimal valorInteres, out string tipoInteres)
        {
            name = DebtorNameBox.Text.Trim();
            concept = ConceptBox.Text.Trim();
            amount = 0;
            limiteCredito = 0m;
            tieneInteres = InterestEnabledCheckBox.IsChecked == true;
            valorInteres = 0m;
            tipoInteres = ObtenerTipoInteresSeleccionado();

            if (name.Length == 0)
            {
                ShowStatus("El nombre del deudor es obligatorio.", false);
                DebtorNameBox.Focus();
                return false;
            }
            if (!TryParseAmount(AmountBox.Text, out amount) || amount <= 0)
            {
                ShowStatus("Introduce una deuda valida y mayor que cero.", false);
                AmountBox.Focus();
                return false;
            }
            if (CreditLimitBox != null && !string.IsNullOrWhiteSpace(CreditLimitBox.Text))
            {
                if (!TryParseAmount(CreditLimitBox.Text, out limiteCredito) || limiteCredito < 0)
                {
                    ShowStatus("Introduce un limite de credito valido (o dejalo vacio para sin limite).", false);
                    CreditLimitBox.Focus();
                    return false;
                }
            }
            if (tieneInteres)
            {
                if (!TryParseAmount(InterestValueBox.Text, out valorInteres) || valorInteres <= 0)
                {
                    ShowStatus("Introduce un porcentaje o monto de interes valido mayor que cero.", false);
                    InterestValueBox.Focus();
                    return false;
                }
            }
            return true;
        }

        private void InterestEnabledCheckBox_Changed(object sender, RoutedEventArgs e) => ActualizarVistaInteres();
        private void InterestInputs_Changed(object sender, TextChangedEventArgs e) => ActualizarVistaInteres();
        private void InterestTypeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e) => ActualizarVistaInteres();

        private string ObtenerTipoInteresSeleccionado()
        {
            if (InterestTypeCombo?.SelectedItem is ComboBoxItem item && item.Tag is string tag && !string.IsNullOrWhiteSpace(tag))
            {
                return tag;
            }
            return "PorcentajeSaldo";
        }

        private void SeleccionarTipoInteresCombo(string? tipo)
        {
            if (InterestTypeCombo == null) return;
            foreach (ComboBoxItem item in InterestTypeCombo.Items)
            {
                if (string.Equals(item.Tag?.ToString(), tipo, StringComparison.OrdinalIgnoreCase))
                {
                    InterestTypeCombo.SelectedItem = item;
                    return;
                }
            }
            InterestTypeCombo.SelectedIndex = 0;
        }

        private string ObtenerFrecuenciaInteresSeleccionada()
        {
            if (InterestFrequencyCombo?.SelectedItem is ComboBoxItem item && item.Tag is string tag && !string.IsNullOrWhiteSpace(tag))
            {
                return tag;
            }
            return "Unico";
        }

        private void SeleccionarFrecuenciaInteresCombo(string? frecuencia)
        {
            if (InterestFrequencyCombo == null) return;
            foreach (ComboBoxItem item in InterestFrequencyCombo.Items)
            {
                if (string.Equals(item.Tag?.ToString(), frecuencia, StringComparison.OrdinalIgnoreCase))
                {
                    InterestFrequencyCombo.SelectedItem = item;
                    return;
                }
            }
            InterestFrequencyCombo.SelectedIndex = 0;
        }

        private void ActualizarVistaInteres()
        {
            if (InterestOptionsPanel == null || InterestPreviewText == null || InterestEnabledCheckBox == null) return;

            bool habilitado = InterestEnabledCheckBox.IsChecked == true;
            InterestOptionsPanel.IsEnabled = habilitado;

            if (!habilitado)
            {
                InterestPreviewText.Text = "Sin interes aplicado";
                return;
            }

            TryParseAmount(AmountBox.Text, out decimal monto);
            TryParseAmount(InterestValueBox.Text, out decimal valor);
            decimal abonado = _selectedDebtor?.TotalAbonado ?? 0m;
            string frecuencia = ObtenerFrecuenciaInteresSeleccionada();
            DateTime fechaInicio = (_selectedDebtor != null && _selectedDebtor.TieneInteres && string.Equals(_selectedDebtor.FrecuenciaInteres, frecuencia, StringComparison.OrdinalIgnoreCase))
                ? _selectedDebtor.FechaInicioInteres
                : DateTime.Now;
            decimal acumulado = (_selectedDebtor != null && _selectedDebtor.TieneInteres)
                ? _selectedDebtor.InteresAcumulado
                : 0m;

            var preview = new Deudor
            {
                MontoOriginal = Math.Max(0m, monto),
                TotalAbonado = abonado,
                TieneInteres = true,
                PorcentajeInteres = Math.Max(0m, valor),
                TipoInteres = ObtenerTipoInteresSeleccionado(),
                FrecuenciaInteres = frecuencia,
                FechaInicioInteres = fechaInicio,
                InteresAcumulado = acumulado
            };

            var culture = CultureInfo.GetCultureInfo("es-MX");
            if (string.Equals(frecuencia, "Unico", StringComparison.OrdinalIgnoreCase))
            {
                InterestPreviewText.Text = $"Interes: {preview.InteresCalculado.ToString("C2", culture)} · Total a pagar: {preview.TotalConInteres.ToString("C2", culture)}";
            }
            else
            {
                string sufijo = frecuencia switch
                {
                    "Diario" => "dia",
                    "Semanal" => "semana",
                    "Mensual" => "mes",
                    _ => "periodo"
                };
                InterestPreviewText.Text = $"+{preview.InteresPorPeriodo.ToString("C2", culture)} / {sufijo} ({preview.PeriodosInteresTranscurridos} transcurridos = {preview.InteresCalculado.ToString("C2", culture)}) · Total: {preview.TotalConInteres.ToString("C2", culture)}";
            }
        }
        private static bool TryParseAmount(string text, out decimal amount)
        {
            const NumberStyles styles = NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite | NumberStyles.AllowDecimalPoint;
            return decimal.TryParse(text, styles, CultureInfo.GetCultureInfo("en-US"), out amount) ||
                   decimal.TryParse(text, styles, CultureInfo.GetCultureInfo("es-MX"), out amount) ||
                   decimal.TryParse(text, styles, CultureInfo.InvariantCulture, out amount);
        }
        private bool CanWrite()
        {
            if (!_loadFailed) return true;
            ShowStatus("No se guardaron cambios porque los datos contienen informacion invalida.", false);
            return false;
        }
        private bool TrySave(IEnumerable<Deudor> debtors)
        {
            try
            {
                PrestamoDB.Save(debtors);
                return true;
            }
            catch (Exception exception)
            {
                ShowStatus($"No se pudo guardar la informacion: {exception.Message}", false);
                return false;
            }
        }
        private void ReplaceDebtor(Deudor oldDebtor, Deudor updatedDebtor)
        {
            var index = Debtors.IndexOf(oldDebtor);
            if (index >= 0)
            {
                Debtors[index] = updatedDebtor;
            }
        }
        private void SelectDebtor(Deudor debtor)
        {
            DebtorGrid.SelectedItem = debtor;
            DebtorGrid.ScrollIntoView(debtor);
        }
        private void ClearSearchAndSelect(Deudor debtor)
        {
            SearchBox.Clear();
            DebtorsView.Refresh();
            SelectDebtor(debtor);
        }
        private static Deudor CopyDebtor(Deudor debtor) => new()
        {
            Id = debtor.Id,
            Nombre = debtor.Nombre,
            Telefono = debtor.Telefono,
            Concepto = debtor.Concepto,
            MontoOriginal = debtor.MontoOriginal,
            TotalAbonado = debtor.TotalAbonado,
            LimiteCredito = debtor.LimiteCredito,
            TieneInteres = debtor.TieneInteres,
            PorcentajeInteres = debtor.PorcentajeInteres,
            TipoInteres = debtor.TipoInteres,
            FrecuenciaInteres = debtor.FrecuenciaInteres,
            FechaInicioInteres = debtor.FechaInicioInteres,
            InteresAcumulado = debtor.InteresAcumulado,
            Abonos = debtor.Abonos.ToList()
        };
        private static string CombineConcepts(string current, string added) =>
            string.Join("; ", new[] { current.Trim(), added.Trim() }.Where(value => value.Length > 0));
        private int GetNextId() => checked(Debtors.Select(debtor => debtor.Id).DefaultIfEmpty(0).Max() + 1);
        private void SetNextId()
        {
            if (_selectedDebtor is not null)
            {
                DebtorIdBox.Text = _selectedDebtor.Id.ToString(CultureInfo.InvariantCulture);
                return;
            }
            try
            {
                DebtorIdBox.Text = GetNextId().ToString(CultureInfo.InvariantCulture);
            }
            catch (OverflowException)
            {
                DebtorIdBox.Clear();
            }
        }
        private void UpdateSelectionButtons()
        {
            var hasSelection = _selectedDebtor is not null && !_loadFailed;
            DeleteButton.IsEnabled = hasSelection;
            ModifyButton.IsEnabled = hasSelection;
            PayButton.IsEnabled = hasSelection && _selectedDebtor!.SaldoRestante > 0;
            LiquidateButton.IsEnabled = hasSelection && _selectedDebtor!.SaldoRestante > 0;
            ViewHistoryButton.IsEnabled = hasSelection;
            WhatsAppButton.IsEnabled = hasSelection && _selectedDebtor!.SaldoRestante > 0;
            WhatsAppButton.Content = LicenciaService.EsPremium() ? "📨 Enviar recordatorio" : "📨 Enviar recordatorio 🔒";
        }
        private void UpdateDashboardKPIs()
        {
            var culture = CultureInfo.GetCultureInfo("es-MX");
            var totalDeuda = Debtors.Where(d => d.SaldoRestante > 0).Sum(d => d.SaldoRestante);
            var totalRecuperado = Debtors.Sum(d => d.TotalAbonado);
            var clientesActivos = Debtors.Count(d => d.SaldoRestante > 0);
            KpiDeudaTotal.Text = totalDeuda.ToString("C2", culture);
            KpiTotalRecuperado.Text = totalRecuperado.ToString("C2", culture);
            KpiClientesActivos.Text = LicenciaService.EsPremium()
                ? clientesActivos.ToString()
                : $"{clientesActivos} / 5";
        }
        private void ClearForm()
        {
            DebtorNameBox.Clear();
            DebtorPhoneBox.Clear();
            ConceptBox.Clear();
            AmountBox.Clear();
            CreditLimitBox?.Clear();
            InterestEnabledCheckBox.IsChecked = false;
            InterestValueBox.Clear();
            if (InterestTypeCombo != null) InterestTypeCombo.SelectedIndex = 0;
            if (InterestFrequencyCombo != null) InterestFrequencyCombo.SelectedIndex = 0;
            ActualizarVistaInteres();
            PaymentAmountBox.Clear();
            StatusText.Text = string.Empty;
            _successStatusVisible = false;
        }
        private void ShowStatus(string message, bool succeeded)
        {
            StatusText.Text = message;
            StatusText.Foreground = succeeded ? System.Windows.Media.Brushes.ForestGreen : System.Windows.Media.Brushes.Firebrick;
            _successStatusVisible = succeeded;

            ToastNotification.Show(message, succeeded ? ToastType.Success : ToastType.Warning);
        }
    }
}