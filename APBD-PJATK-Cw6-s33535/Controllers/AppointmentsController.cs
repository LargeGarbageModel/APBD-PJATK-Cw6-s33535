using System.Data;
using APBD_PJATK_Cw6_s33535.DTOs;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;

namespace APBD_PJATK_Cw6_s33535.Controllers;

[ApiController]
[Route("api/appointments")]
public class AppointmentsController : ControllerBase
{
    private readonly string _connectionString;

    public AppointmentsController(IConfiguration configuration)
    {
        _connectionString = configuration.GetConnectionString("DefaultConnection")!;
    }

    // GET /api/appointments?status=Scheduled&patientLastName=Kowalska
    [HttpGet]
    public async Task<IActionResult> GetAll([FromQuery] string? status, [FromQuery] string? patientLastName)
    {
        var result = new List<AppointmentListDto>();

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        await using var command = new SqlCommand("""
            SELECT
                a.IdAppointment,
                a.AppointmentDate,
                a.Status,
                a.Reason,
                p.FirstName + ' ' + p.LastName AS PatientFullName,
                p.Email AS PatientEmail
            FROM dbo.Appointments a
            JOIN dbo.Patients p ON p.IdPatient = a.IdPatient
            WHERE (@Status IS NULL OR a.Status = @Status)
              AND (@PatientLastName IS NULL OR p.LastName = @PatientLastName)
            ORDER BY a.AppointmentDate;
            """, connection);

        command.Parameters.Add("@Status", SqlDbType.NVarChar, 30).Value =
            (object?)status ?? DBNull.Value;

        command.Parameters.Add("@PatientLastName", SqlDbType.NVarChar, 80).Value =
            (object?)patientLastName ?? DBNull.Value;

        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            result.Add(new AppointmentListDto
            {
                IdAppointment    = reader.GetInt32(0),
                AppointmentDate  = reader.GetDateTime(1),
                Status           = reader.GetString(2),
                Reason           = reader.GetString(3),
                PatientFullName  = reader.GetString(4),
                PatientEmail     = reader.GetString(5)
            });
        }

        return Ok(result);
    }

    // GET /api/appointments/3
    [HttpGet("{id:int}")]
    public async Task<IActionResult> GetById(int id)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        await using var command = new SqlCommand("""
            SELECT
                a.IdAppointment,
                a.AppointmentDate,
                a.Status,
                a.Reason,
                a.InternalNotes,
                a.CreatedAt,
                p.FirstName + ' ' + p.LastName AS PatientFullName,
                p.Email,
                p.PhoneNumber,
                d.FirstName + ' ' + d.LastName AS DoctorFullName,
                d.LicenseNumber,
                s.Name AS Specialization
            FROM dbo.Appointments a
            JOIN dbo.Patients p       ON p.IdPatient        = a.IdPatient
            JOIN dbo.Doctors d        ON d.IdDoctor         = a.IdDoctor
            JOIN dbo.Specializations s ON s.IdSpecialization = d.IdSpecialization
            WHERE a.IdAppointment = @Id;
            """, connection);

        command.Parameters.Add("@Id", SqlDbType.Int).Value = id;

        await using var reader = await command.ExecuteReaderAsync();

        if (!await reader.ReadAsync())
            return NotFound(new { message = "Wizyta nie istnieje." });

        var dto = new AppointmentDetailsDto
        {
            IdAppointment   = reader.GetInt32(0),
            AppointmentDate = reader.GetDateTime(1),
            Status          = reader.GetString(2),
            Reason          = reader.GetString(3),
            InternalNotes   = reader.IsDBNull(4) ? null : reader.GetString(4),
            CreatedAt       = reader.GetDateTime(5),
            PatientFullName = reader.GetString(6),
            PatientEmail    = reader.GetString(7),
            PatientPhoneNumber    = reader.GetString(8),
            DoctorFullName  = reader.GetString(9),
            DoctorLicenseNumber   = reader.GetString(10),
            SpecializationName  = reader.GetString(11)
        };

        return Ok(dto);
    }

    // POST /api/appointments
    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateAppointmentRequestDto request)
    {
        // --- walidacja wejścia ---
        if (string.IsNullOrWhiteSpace(request.Reason) || request.Reason.Length > 250)
            return BadRequest(new { message = "Reason jest wymagany i max 250 znaków." });

        if (request.AppointmentDate <= DateTime.UtcNow)
            return BadRequest(new { message = "Data wizyty nie może być w przeszłości." });

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        // --- czy pacjent istnieje i jest aktywny ---
        await using var patientCmd = new SqlCommand(
            "SELECT COUNT(1) FROM dbo.Patients WHERE IdPatient = @Id AND IsActive = 1;",
            connection);
        patientCmd.Parameters.Add("@Id", SqlDbType.Int).Value = request.IdPatient;
        int patientCount = (int)(await patientCmd.ExecuteScalarAsync())!;

        if (patientCount == 0)
            return BadRequest(new { message = "Pacjent nie istnieje lub jest nieaktywny." });

        // --- czy lekarz istnieje i jest aktywny ---
        await using var doctorCmd = new SqlCommand(
            "SELECT COUNT(1) FROM dbo.Doctors WHERE IdDoctor = @Id AND IsActive = 1;",
            connection);
        doctorCmd.Parameters.Add("@Id", SqlDbType.Int).Value = request.IdDoctor;
        int doctorCount = (int)(await doctorCmd.ExecuteScalarAsync())!;

        if (doctorCount == 0)
            return BadRequest(new { message = "Lekarz nie istnieje lub jest nieaktywny." });

        // --- czy lekarz nie ma już wizyty w tym samym terminie ---
        await using var conflictCmd = new SqlCommand("""
            SELECT COUNT(1)
            FROM dbo.Appointments
            WHERE IdDoctor = @IdDoctor
              AND AppointmentDate = @Date
              AND Status = 'Scheduled';
            """, connection);
        conflictCmd.Parameters.Add("@IdDoctor", SqlDbType.Int).Value = request.IdDoctor;
        conflictCmd.Parameters.Add("@Date", SqlDbType.DateTime2).Value = request.AppointmentDate;
        int conflict = (int)(await conflictCmd.ExecuteScalarAsync())!;

        if (conflict > 0)
            return Conflict(new { message = "Lekarz ma już wizytę w tym terminie." });

        // --- INSERT i zwróć nowe Id ---
        await using var insertCmd = new SqlCommand("""
            INSERT INTO dbo.Appointments (IdPatient, IdDoctor, AppointmentDate, Status, Reason, InternalNotes)
            OUTPUT INSERTED.IdAppointment
            VALUES (@IdPatient, @IdDoctor, @Date, 'Scheduled', @Reason, NULL);
            """, connection);

        insertCmd.Parameters.Add("@IdPatient", SqlDbType.Int).Value = request.IdPatient;
        insertCmd.Parameters.Add("@IdDoctor", SqlDbType.Int).Value = request.IdDoctor;
        insertCmd.Parameters.Add("@Date", SqlDbType.DateTime2).Value = request.AppointmentDate;
        insertCmd.Parameters.Add("@Reason", SqlDbType.NVarChar, 250).Value = request.Reason.Trim();

        int newId = (int)(await insertCmd.ExecuteScalarAsync())!;

        return CreatedAtAction(nameof(GetById), new { id = newId }, new { idAppointment = newId });
    }

    // PUT /api/appointments/3
    [HttpPut("{id:int}")]
    public async Task<IActionResult> Update(int id, [FromBody] UpdateAppointmentRequestDto request)
    {
        // --- walidacja wejścia ---
        var allowed = new[] { "Scheduled", "Completed", "Cancelled" };
        if (!allowed.Contains(request.Status))
            return BadRequest(new { message = "Status musi być: Scheduled, Completed lub Cancelled." });

        if (string.IsNullOrWhiteSpace(request.Reason) || request.Reason.Length > 250)
            return BadRequest(new { message = "Reason jest wymagany i max 250 znaków." });

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        // --- pobierz obecny stan wizyty ---
        await using var selectCmd = new SqlCommand(
            "SELECT Status, AppointmentDate FROM dbo.Appointments WHERE IdAppointment = @Id;",
            connection);
        selectCmd.Parameters.Add("@Id", SqlDbType.Int).Value = id;

        await using var reader = await selectCmd.ExecuteReaderAsync();
        if (!await reader.ReadAsync())
            return NotFound(new { message = "Wizyta nie istnieje." });

        string currentStatus = reader.GetString(0);
        DateTime currentDate  = reader.GetDateTime(1);
        await reader.CloseAsync();

        // --- reguła: Completed — nie zmieniaj daty ---
        if (currentStatus == "Completed" && request.AppointmentDate != currentDate)
            return Conflict(new { message = "Nie można zmieniać terminu zakończonej wizyty." });

        // --- czy pacjent i lekarz są aktywni ---
        await using var patientCmd = new SqlCommand(
            "SELECT COUNT(1) FROM dbo.Patients WHERE IdPatient = @Id AND IsActive = 1;",
            connection);
        patientCmd.Parameters.Add("@Id", SqlDbType.Int).Value = request.IdPatient;
        if ((int)(await patientCmd.ExecuteScalarAsync())! == 0)
            return BadRequest(new { message = "Pacjent nie istnieje lub jest nieaktywny." });

        await using var doctorCmd = new SqlCommand(
            "SELECT COUNT(1) FROM dbo.Doctors WHERE IdDoctor = @Id AND IsActive = 1;",
            connection);
        doctorCmd.Parameters.Add("@Id", SqlDbType.Int).Value = request.IdDoctor;
        if ((int)(await doctorCmd.ExecuteScalarAsync())! == 0)
            return BadRequest(new { message = "Lekarz nie istnieje lub jest nieaktywny." });

        // --- konflikt terminu (pomijamy bieżącą wizytę) ---
        await using var conflictCmd = new SqlCommand("""
            SELECT COUNT(1)
            FROM dbo.Appointments
            WHERE IdDoctor = @IdDoctor
              AND AppointmentDate = @Date
              AND Status = 'Scheduled'
              AND IdAppointment <> @Id;
            """, connection);
        conflictCmd.Parameters.Add("@IdDoctor", SqlDbType.Int).Value = request.IdDoctor;
        conflictCmd.Parameters.Add("@Date", SqlDbType.DateTime2).Value = request.AppointmentDate;
        conflictCmd.Parameters.Add("@Id", SqlDbType.Int).Value = id;

        if ((int)(await conflictCmd.ExecuteScalarAsync())! > 0)
            return Conflict(new { message = "Lekarz ma już inną wizytę w tym terminie." });

        // --- UPDATE ---
        await using var updateCmd = new SqlCommand("""
            UPDATE dbo.Appointments
            SET
                IdPatient       = @IdPatient,
                IdDoctor        = @IdDoctor,
                AppointmentDate = @Date,
                Status          = @Status,
                Reason          = @Reason,
                InternalNotes   = @InternalNotes
            WHERE IdAppointment = @Id;
            """, connection);

        updateCmd.Parameters.Add("@Id", SqlDbType.Int).Value = id;
        updateCmd.Parameters.Add("@IdPatient", SqlDbType.Int).Value = request.IdPatient;
        updateCmd.Parameters.Add("@IdDoctor", SqlDbType.Int).Value = request.IdDoctor;
        updateCmd.Parameters.Add("@Date", SqlDbType.DateTime2).Value = request.AppointmentDate;
        updateCmd.Parameters.Add("@Status", SqlDbType.NVarChar, 30).Value = request.Status;
        updateCmd.Parameters.Add("@Reason", SqlDbType.NVarChar, 250).Value = request.Reason.Trim();
        updateCmd.Parameters.Add("@InternalNotes", SqlDbType.NVarChar, 500).Value =
            string.IsNullOrWhiteSpace(request.InternalNotes)
                ? DBNull.Value
                : request.InternalNotes.Trim();

        await updateCmd.ExecuteNonQueryAsync();
        return Ok(new { message = "Wizyta zaktualizowana." });
    }

    // DELETE /api/appointments/3
    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Delete(int id)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        // --- sprawdź czy wizyta istnieje i jaki ma status ---
        await using var selectCmd = new SqlCommand(
            "SELECT Status FROM dbo.Appointments WHERE IdAppointment = @Id;",
            connection);
        selectCmd.Parameters.Add("@Id", SqlDbType.Int).Value = id;

        var status = await selectCmd.ExecuteScalarAsync();

        if (status is null)
            return NotFound(new { message = "Wizyta nie istnieje." });

        if ((string)status == "Completed")
            return Conflict(new { message = "Nie można usunąć zakończonej wizyty." });

        // --- DELETE ---
        await using var deleteCmd = new SqlCommand(
            "DELETE FROM dbo.Appointments WHERE IdAppointment = @Id;",
            connection);
        deleteCmd.Parameters.Add("@Id", SqlDbType.Int).Value = id;

        await deleteCmd.ExecuteNonQueryAsync();
        return NoContent();
    }
}