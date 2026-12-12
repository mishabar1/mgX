using MG.Server.BL;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace MG.Server.Controllers
{
    [Route("api/[controller]")]
    [ApiController]
    [Produces("application/json")]
    public class UserController : ControllerBase
    {
        UserBL _userBL;
        private readonly ILogger<UserController> _logger;
        public UserController(UserBL userBL, ILogger<UserController> logger)
        {
            _userBL = userBL;
            _logger = logger;
        }

        [HttpPost("Login")]
        public async Task<IActionResult> Login(LoginData data)
        {
            _logger.LogTrace("Login");

            var result = await _userBL.Login(data);
            if (result == null) return BadRequest(new { error = "A name is required." });

            return Ok(result);
        }

        // The language the signed-in user reads 2D games in. The user is the one in the token.
        [HttpPost("SetLang")]
        public async Task<IActionResult> SetLang(SetLangData data)
        {
            _logger.LogTrace("SetLang");
            var userId = User?.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
            return Ok(await _userBL.SetLang(userId, data.lang));
        }

        [HttpGet("TensofFlowTest")]
        public async Task<IActionResult> TensofFlowTest()
        {
            _logger.LogTrace("TensofFlowTest");
            await _userBL.TensofFlowTest();
            return Ok(new {ok=true});
        }
    }

    public class LoginData
    {
        public string name { get; set; }
    }

    public class SetLangData
    {
        public string lang { get; set; }
    }
}
