using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace TestMigration.Controllers;

[ApiController]
[Route("users")]
public class UsersController(ApplicationDbContext context) : ControllerBase
{
    [HttpPost]
    public async Task<IActionResult> Create(string name)
    {
        var user = new User { Name = name };
        context.Users.Add(user);
        await context.SaveChangesAsync();
        return Ok(user);
    }

    [HttpGet]
    public async Task<IActionResult> Get()
    {
        return Ok(await context.Users.ToListAsync());
    }
}
